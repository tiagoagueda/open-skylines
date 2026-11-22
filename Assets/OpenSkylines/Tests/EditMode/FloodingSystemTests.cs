using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.People;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;
using TravelMode = OpenSkylines.Core.Traffic.TravelMode;

namespace OpenSkylines.Tests
{
    /// <summary>Water on the lanes of a traffic network: slower, then closed, and agents going round.</summary>
    public class FloodedTrafficTests
    {
        // 3 by 3 grid, 100 m blocks. Node id = x * 3 + z, at (x * 100, 0, z * 100).
        const int West = 1, South = 3, Centre = 4, North = 5, NorthEast = 8;

        static TrafficNetwork Grid() => GridNetwork.Build(new GridNetwork.Options { FourWayControl = IntersectionControl.Uncontrolled });

        static bool Uses(Route route, TrafficNetwork network, int lane)
        {
            foreach (RouteStep step in route.Steps)
            {
                if (step.Traversable == network.LaneTraversable(lane))
                {
                    return true;
                }
            }

            return false;
        }

        [Test]
        public void ShallowWaterSlowsALaneAndDeepWaterClosesItToCarsFirst()
        {
            TrafficNetwork network = Grid();
            int lane = GridNetwork.DrivingLane(network, Centre, North);
            float dry = network.SpeedLimitOf(lane, TravelMode.Car);
            network.SetWater(lane, 60);
            Assert.That(network.SpeedLimitOf(lane, TravelMode.Car), Is.LessThan(dry));
            Assert.That(network.IsFloodedFor(lane, TravelMode.Car), Is.False);

            network.SetWater(lane, 350);
            Assert.That(network.IsFloodedFor(lane, TravelMode.Car), Is.True);
            Assert.That(network.IsFloodedFor(lane, TravelMode.Bus), Is.False, "buses wade deeper");
            Assert.That(network.WetLanes, Is.EqualTo(1));

            network.SetWater(lane, 0);
            Assert.That(network.WetLanes, Is.Zero);
            Assert.That(network.SpeedLimitOf(lane, TravelMode.Car), Is.EqualTo(dry));
        }

        [Test]
        public void RoutesGoRoundAFloodedStreet()
        {
            TrafficNetwork network = Grid();
            var pathfinder = new Pathfinder(network);
            int start = GridNetwork.DrivingLane(network, South, Centre);
            int end = GridNetwork.DrivingLane(network, North, NorthEast);
            int flooded = GridNetwork.DrivingLane(network, Centre, North);
            Route dry = pathfinder.Find(TravelMode.Car, 13.9f, start, 10f, end, 50f);
            Assert.That(Uses(dry, network, flooded), Is.True, "straight on when dry");

            network.SetWater(flooded, 400);
            Route wet = pathfinder.Find(TravelMode.Car, 13.9f, start, 10f, end, 50f);
            Assert.That(wet, Is.Not.Null);
            Assert.That(Uses(wet, network, flooded), Is.False);
            // Round by the west: coming in from the east would need a U-turn at North to head for NorthEast.
            Assert.That(Uses(wet, network, GridNetwork.DrivingLane(network, Centre, West)), Is.True);

            // 40 cm slows a bus so much that it prefers the dry way round, but it can still drive in when it must.
            Assert.That(pathfinder.Find(TravelMode.Car, 13.9f, start, 10f, flooded, 50f), Is.Null, "no car drives into 40 cm");
            Route bus = pathfinder.Find(TravelMode.Bus, 13.9f, start, 10f, flooded, 50f);
            Assert.That(bus, Is.Not.Null, "a bus still goes through 40 cm");
            Assert.That(Uses(bus, network, flooded), Is.True);
        }

        [TestCase(DetailMode.Everything)]
        [TestCase(DetailMode.Nothing)]
        public void ACarOnItsWayGoesRoundAStreetThatFloodsAhead(DetailMode detail)
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            sim.SetDetail(detail, default);
            int flooded = GridNetwork.DrivingLane(network, Centre, North);
            int id = sim.AddTrip(TravelMode.Car, GridNetwork.DrivingLane(network, South, Centre), 5f,
                GridNetwork.DrivingLane(network, North, NorthEast), 50f, 0);
            Assert.That(Uses(sim.Agents[id].Route, network, flooded), Is.True);

            ulong tick = 0;
            sim.Step(++tick);
            network.SetWater(flooded, 400);
            bool onFlooded = false;
            for (int i = 0; i < 3 * 60 * SimConstants.TicksPerSecond && !sim.Agents[id].Finished; i++)
            {
                sim.Step(++tick);
                TrafficAgent car = sim.Agents[id];
                onFlooded |= !car.Finished && car.CurrentStep.Traversable == network.LaneTraversable(flooded);
            }

            Assert.That(sim.Agents[id].Arrived, Is.True);
            Assert.That(onFlooded, Is.False);
            Assert.That(sim.Stats.FloodReroutes, Is.EqualTo(1));
        }

        [Test]
        public void ATripWithNoWayLeftIsGivenUp()
        {
            TrafficNetwork network = Grid();
            var sim = new TrafficSim(network);
            int end = GridNetwork.DrivingLane(network, Centre, North);
            int id = sim.AddTrip(TravelMode.Car, GridNetwork.DrivingLane(network, South, Centre), 5f, end, 50f, 0);
            ulong tick = 0;
            sim.Step(++tick);
            network.SetWater(end, 500);
            for (int i = 0; i < 2 * 60 * SimConstants.TicksPerSecond && !sim.Agents[id].Finished; i++)
            {
                sim.Step(++tick);
            }

            Assert.That(sim.Agents[id].Finished, Is.True);
            Assert.That(sim.Agents[id].Arrived, Is.False);
            Assert.That(sim.Stats.FloodRemovals, Is.EqualTo(1));
        }

        [Test]
        public void PedestriansWadeWhereBicyclesCannot()
        {
            TrafficNetwork network = Grid();
            int sidewalk = GridNetwork.Sidewalk(network, Centre, North);
            network.SetWater(sidewalk, 200);
            Assert.That(network.IsFloodedFor(sidewalk, TravelMode.Walk), Is.False);
            Assert.That(network.SpeedLimitOf(sidewalk, TravelMode.Walk), Is.LessThan(1f));
            int lane = GridNetwork.DrivingLane(network, Centre, North);
            network.SetWater(lane, 200);
            Assert.That(network.IsFloodedFor(lane, TravelMode.Bike), Is.True);
            Assert.That(network.IsFloodedFor(lane, TravelMode.Car), Is.False);
        }
    }

    /// <summary>Rain the drains cannot take standing on the streets, reaching traffic, households and the sanitation field.</summary>
    public class FloodingSystemTests
    {
        World m_World;
        UtilitySystem m_System;
        EntityManager Em => m_World.EntityManager;

        /// <summary>A cloudburst: 40 mm an hour, 32 of which runs off.</summary>
        static readonly WeatherSample Cloudburst = new WeatherSample(150, 1000, 400);
        static readonly WeatherSample Dry = new WeatherSample(200, 0, 0);

        sealed class FlatGround : IGroundwaterGeology
        {
            public long GroundMm(float x, float z) => 0;
            public long NaturalTableMm(float x, float z) => -5_000;
            public long BoreholeYieldMlPerS(float x, float z, int depthM) => 15_000;
            public int RechargePermille(float x, float z) => 250;
        }

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Flooding Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 11, 3, 12)));
            m_System = m_World.CreateSystemManaged<UtilitySystem>();
            UtilityRules.Current = null;
            UtilityStatus.Clear();
            GroundwaterSession.Override(new FlatGround());
            SanitationSession.Reset();
            CityMarkets.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GroundwaterSession.Override(null);
            GroundwaterSession.Reset();
            SanitationSession.Reset();
            CityMarkets.Reset();
            UtilityStatus.Clear();
        }

        void Apply(ISimCommand command) => command.Apply(Em, 0);

        /// <summary>A 2 by 2 block grid with water under every road and no drains at all.</summary>
        void Town()
        {
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            foreach (float line in new[] { -100f, 0f, 100f })
            {
                foreach (float mid in new[] { -50f, 50f })
                {
                    foreach (float3 p in new[] { new float3(mid, 0, line), new float3(line, 0, mid) })
                    {
                        Apply(new LayRoadUtilityCommand(p, UtilityKind.Water, 150));
                    }
                }
            }

            Apply(new PlaceUtilityFacilityCommand("water.bulk_connection", new float3(-300, 0, 100), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("water.pipe_300", new float3(-300, 0, 100), new float3(-100, 0, 100), editor: true));
        }

        void Hours(int hours, WeatherSample weather)
        {
            m_System.TestWeather = weather;
            for (int i = 0; i < hours * 6; i++)
            {
                EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
                SimClock clock = q.GetSingleton<SimClock>();
                clock.CalendarMs += 10 * GameCalendar.MsPerMinute;
                q.SetSingleton(clock);
                q.Dispose();
                m_System.SolveNow();
            }
        }

        Entity StreetAt(float3 p) => RoadNetworkEditor.FindSegment(Em, p, 2f, out _);

        [Test]
        public void ACloudburstOnStreetsWithoutDrainsFloodsThemUntilCarsCannotPass()
        {
            Town();
            Entity street = StreetAt(new float3(50, 0, 0));
            Hours(1, Cloudburst);
            int afterAnHour = StreetWater.DepthMmOf(street);
            Assert.That(afterAnHour, Is.InRange(StreetFlooding.DampMm, StreetFlooding.WadeLimitMm(Wader.Car) - 1), "wet and slow, still open");
            Assert.That(UtilityStatus.FloodedSegments, Does.Contain(street));

            Hours(4, Cloudburst);
            Assert.That(StreetWater.DepthMmOf(street), Is.GreaterThanOrEqualTo(StreetFlooding.WadeLimitMm(Wader.Car)));
            Assert.That(UtilityStatus.ClosedSegments, Is.GreaterThan(0));

            // Three dry days: the gutters and verges take it away.
            Hours(72, Dry);
            Assert.That(StreetWater.DepthMmOf(street), Is.LessThan(StreetFlooding.DampMm));
            Assert.That(UtilityStatus.ClosedSegments, Is.Zero);
        }

        [Test]
        public void StormDrainsKeepTheStreetsClear()
        {
            Town();
            Apply(new LayRoadUtilityCommand(new float3(50, 0, 0), UtilityKind.Storm, 600));
            var outfall = new PlaceUtilityFacilityCommand("storm.outfall", new float3(250, 0, 0), 0f, editor: true);
            Apply(outfall);
            Assume.That(outfall.Placed, Is.Not.EqualTo(Entity.Null), outfall.Reason);
            Apply(new BuildUtilityLineCommand("storm.pipe_600", new float3(100, 0, 0), new float3(250, 0, 0), editor: true));
            Hours(2, Cloudburst);
            Assert.That(StreetWater.DepthMmOf(StreetAt(new float3(50, 0, 0))), Is.LessThan(StreetFlooding.DampMm));
            Assert.That(StreetWater.DepthMmOf(StreetAt(new float3(-50, 0, -100))), Is.GreaterThan(StreetFlooding.DampMm), "the undrained streets do flood");
        }

        [Test]
        public void TrafficSlowsAndClosesTheFloodedRoadsLanes()
        {
            var lanes = m_World.CreateSystemManaged<LaneNetworkSystem>();
            var traffic = m_World.CreateSystemManaged<TrafficSystem>();
            Town();
            Entity street = StreetAt(new float3(50, 0, 0));
            lanes.Update();
            traffic.Update();
            TrafficSim sim = traffic.Sim;
            Assert.That(sim, Is.Not.Null);

            Hours(5, Cloudburst);
            traffic.Update();
            int closed = 0;
            foreach (Lane lane in sim.Network.Lanes)
            {
                if (lane.IsWalkway || sim.Network.WaterOn(lane.Id) == 0)
                {
                    continue;
                }

                if (sim.Network.IsFloodedFor(lane.Id, TravelMode.Car))
                {
                    closed++;
                }
            }

            Assert.That(closed, Is.GreaterThan(0));
            Assert.That(sim.Network.WetLanes, Is.GreaterThanOrEqualTo(closed));
            Assert.That(StreetWater.DepthMmOf(street), Is.GreaterThanOrEqualTo(StreetFlooding.WadeLimitMm(Wader.Car)));
        }

        [Test]
        public void HomesWithSewageWithNowhereToGoAreUnhappierAndWorthLess()
        {
            Town();
            foreach (float3 p in new[] { new float3(-50, 0, -100), new float3(-100, 0, -50), new float3(-50, 0, 0) })
            {
                Apply(new LayRoadUtilityCommand(p, UtilityKind.Sewage, 300));
            }

            var place = new PlaceUtilityFacilityCommand("demand.homes", new float3(-50, 0, -50), 0f, editor: true);
            Apply(place);
            Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null), place.Reason);
            Hours(6, Dry);

            Assert.That(Em.GetComponentData<UtilityService>(place.Placed).Sewage, Is.EqualTo(DrainService.NoOutlet));
            SanitationField field = SanitationSession.Field;
            Assert.That(field.Level(-50, -50, Nuisance.SewageBackup), Is.GreaterThan(900));
            // The utility system plugs the field into the markets on its frame update, which SolveNow skips.
            CityMarkets.Hazards = SanitationSession.Hazards;
            HomeHazards here = CityMarkets.Hazards.At(new float3(-50, 0, -50));
            Assert.That(here.QualityPenalty, Is.GreaterThan(20));
            Assert.That(here.HealthPenalty, Is.GreaterThan(5));
            Assert.That(SanitationSession.LandValuePermille(new float3(-50, 0, -50)), Is.LessThan(900));
            Assert.That(CityMarkets.Hazards.At(new float3(5000, 0, 5000)).QualityPenalty, Is.Zero, "far away nothing is wrong");
        }

        [Test]
        public void StreetWaterAndTheSanitationFieldSurviveSaveAndLoad()
        {
            Town();
            Hours(3, Cloudburst);
            Entity street = StreetAt(new float3(50, 0, 0));
            long depth = StreetWater.DepthUmOf(street);
            int level = SanitationSession.Field.Level(50, 0, Nuisance.Flooding);
            Assert.That(depth, Is.GreaterThan(0));
            Assert.That(level, Is.GreaterThan(0));

            var warnings = new List<string>();
            List<SaveChunk> chunks = WorldSaver.Capture(Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            SanitationSession.Reset();
            Assert.That(StreetWater.Count, Is.Zero);

            using var loaded = new World("Loaded Flooding World");
            Entity clock = loaded.EntityManager.CreateEntity(typeof(SimClock));
            loaded.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 11, 3, 15)));
            WorldSaver.Restore(loaded.EntityManager, chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Entity loadedStreet = RoadNetworkEditor.FindSegment(loaded.EntityManager, new float3(50, 0, 0), 2f, out _);
            Assert.That(StreetWater.DepthUmOf(loadedStreet), Is.EqualTo(depth));
            Assert.That(SanitationSession.Field.Level(50, 0, Nuisance.Flooding), Is.EqualTo(level));
        }
    }
}
