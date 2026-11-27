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
            FloodDamageSession.Reset();
            CityMarkets.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GroundwaterSession.Override(null);
            GroundwaterSession.Reset();
            SanitationSession.Reset();
            FloodDamageSession.Reset();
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

        /// <summary>A finished block of 12 flats beside the street at x = 50, as zoning grows them.</summary>
        Entity Flats(float2 at)
        {
            Entity e = Em.CreateEntity();
            Em.AddComponentData(e, new Core.Zoning.Building
            {
                Footprint = new Core.Zoning.Rect2(at, new float2(0f, -1f), new float2(6f, 5f)),
                Floors = 4, GroundFloorHeight = 3f, UpperFloorHeight = 3f, HousingArea = 1000f, Homes = 12,
            });
            return e;
        }

        /// <summary>Gas mains and fibre ducts under every street, fed by a city gate and an exchange at the west end.</summary>
        void GasAndFibre(long gateWatts = 0)
        {
            foreach (float line in new[] { -100f, 0f, 100f })
            {
                foreach (float mid in new[] { -50f, 50f })
                {
                    foreach (float3 p in new[] { new float3(mid, 0, line), new float3(line, 0, mid) })
                    {
                        Apply(new LayRoadUtilityCommand(p, UtilityKind.Gas, 110));
                        Apply(new LayRoadUtilityCommand(p, UtilityKind.Fibre, 1));
                    }
                }
            }

            Apply(new PlaceUtilityFacilityCommand("gas.city_gate", new float3(-300, 0, -100), 0f, editor: true, capacityOverride: gateWatts));
            Apply(new BuildUtilityLineCommand("gas.pipe_200", new float3(-300, 0, -100), new float3(-100, 0, -100), editor: true));
            Apply(new PlaceUtilityFacilityCommand("fibre.exchange", new float3(-300, 0, 0), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("fibre.cable_288", new float3(-300, 0, 0), new float3(-100, 0, 0), editor: true));
            TelecomPower();
        }

        /// <summary>
        /// A 15 kV line past the telecom sites the tests place: down x = -360
        /// (the exchanges at x = -300, the transmitter at -300, -300) and along
        /// z = 150 (the small cell at 80, 40). The houses are on 400 V, so it
        /// does not reach them.
        /// </summary>
        void TelecomPower()
        {
            Apply(new PlaceUtilityFacilityCommand("power.grid_mv", new float3(-360, 0, -380), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("power.mv_overhead", new float3(-360, 0, -380), new float3(-360, 0, 150), editor: true));
            Apply(new BuildUtilityLineCommand("power.mv_overhead", new float3(-360, 0, 150), new float3(150, 0, 150), editor: true));
        }

        static readonly WeatherSample Winter = new WeatherSample(40, 600);

        [Test]
        public void GasHeatsTheHomesOnItsMainsAndARunDryGateLeavesThemCold()
        {
            Town();
            GasAndFibre();
            Entity flats = Flats(new float2(50f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Hours(3, Winter);
            UtilityService s = Em.GetComponentData<UtilityService>(flats);
            Assert.That(s.HeatedBy, Is.EqualTo(HeatSource.Gas), "the gas main under its street heats it");
            Assert.That(s.Gas, Is.EqualTo(PowerService.On));
            Assert.That(s.HasFibre, Is.True, "and a fibre line reaches it");
            Assert.That(SanitationSession.Field.Level(50f, 20f, Nuisance.HeatCut), Is.Zero);
            Assert.That(UtilityStatus.Gas.Ok, Is.EqualTo(1));

            m_World.Dispose();
            SetUp();
            Town();
            GasAndFibre(gateWatts: 1);
            Entity cold = Flats(new float2(50f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Hours(3, Winter);
            Assert.That(Em.GetComponentData<UtilityService>(cold).HeatCut, Is.True, "the gate has no gas to give");
            Assert.That(SanitationSession.Field.Level(50f, 20f, Nuisance.HeatCut), Is.GreaterThan(500), "a cold home is felt within hours");
            Assert.That(UtilityStatus.HeatCut, Is.EqualTo(1));
        }

        /// <summary>A building on a deep plot north of the grid: its middle is 95 m from the street, its plot's front 3 m.</summary>
        Entity DeepPlot()
        {
            Entity e = Em.CreateEntity();
            var lot = new Core.Zoning.Rect2(new float2(50f, 195f), new float2(0f, -1f), new float2(10f, 92f));
            Em.AddComponentData(e, new Core.Zoning.Building
            {
                Plot = lot,
                Footprint = new Core.Zoning.Rect2(new float2(50f, 195f), new float2(0f, -1f), new float2(6f, 5f)),
                Floors = 2, GroundFloorHeight = 3f, UpperFloorHeight = 3f, HousingArea = 200f, Homes = 2,
            });
            return e;
        }

        [Test]
        public void ABuildingFrontingAStreetWithAMainIsConnectedWithoutAServiceLine()
        {
            Town();
            Entity house = DeepPlot();
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            UtilityConsumer c = Em.GetComponentData<UtilityConsumer>(house);
            Assert.That(c.HasFront, Is.True);
            Assert.That(c.Front.z, Is.EqualTo(103f).Within(0.01f), "its service leaves from the plot's street front");

            Hours(1, Dry);
            Assert.That(Em.GetComponentData<UtilityService>(house).Water, Is.Not.EqualTo(WaterService.NotConnected),
                "the water main under the street it fronts serves it, though its middle is beyond reach");
        }

        /// <summary>A telephone exchange west of the grid and a 600-pair cable along the middle street; with <paramref name="power"/>, a feeder for the exchange.</summary>
        void TelephoneLine(bool power = true)
        {
            Apply(new PlaceUtilityFacilityCommand("copper.exchange", new float3(-300, 0, 0), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("copper.cable_600", new float3(-300, 0, 0), new float3(100, 0, 0), editor: true));
            if (power) TelecomPower();
        }

        [Test]
        public void AnExchangeWithoutPowerLeavesItsLinesDead()
        {
            Town();
            TelephoneLine(power: false);
            Entity flats = Flats(new float2(50f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Hours(1, Dry);
            Assert.That(Em.GetComponentData<UtilityService>(flats).Copper, Is.Not.EqualTo(PowerService.On), "no power at the exchange, no dial tone");
            Assert.That(Em.GetComponentData<UtilityService>(flats).Data, Is.Not.EqualTo(TelecomTechnology.Vdsl));

            TelecomPower();
            Hours(1, Dry);
            Assert.That(Em.GetComponentData<UtilityService>(flats).Copper, Is.EqualTo(PowerService.On), "fed, it serves again");
        }

        [Test]
        public void ACableNetworkCarriesTelevisionAndBroadband()
        {
            Town();
            foreach (float line in new[] { -100f, 0f, 100f })
            {
                foreach (float mid in new[] { -50f, 50f })
                {
                    foreach (float3 p in new[] { new float3(mid, 0, line), new float3(line, 0, mid) })
                    {
                        Apply(new LayRoadUtilityCommand(p, UtilityKind.Coax, 500));
                    }
                }
            }

            Apply(new PlaceUtilityFacilityCommand("coax.headend", new float3(-300, 0, 0), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("coax.trunk", new float3(-300, 0, 0), new float3(-100, 0, 0), editor: true));
            TelecomPower();
            Entity flats = Flats(new float2(50f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Hours(1, Dry);
            UtilityService s = Em.GetComponentData<UtilityService>(flats);
            Assert.That(s.Coax, Is.EqualTo(PowerService.On), "a tap on the cable under its street");
            Assert.That(s.Television, Is.EqualTo(TelecomTechnology.CableTv));
            Assert.That(s.Data, Is.EqualTo(TelecomTechnology.Docsis), "and cable broadband");
            Assert.That(UtilityStatus.Telecom.OnCable, Is.EqualTo(1));
        }

        [Test]
        public void ABuildingOnACurvedStreetIsServedAlongTheCurve()
        {
            Town();
            // A street bowing south from the grid's south-west corner to its south-east one, 80 m out at its middle.
            var curve = Bezier3.FromQuadratic(new float3(-100, 0, -100), new float3(0, 0, -260), new float3(100, 0, -100));
            var road = new BuildRoadCommand(curve, Core.Terrain.TerraformContext.ScenarioEditor);
            Apply(road);
            float3 apex = curve.Position(0.5f);
            Assume.That(StreetAt(apex), Is.Not.EqualTo(Entity.Null), "the curved street is built");
            Apply(new LayRoadUtilityCommand(apex, UtilityKind.Water, 150));

            // A house on the outside of the bend, its plot's front facing the street's middle.
            Entity e = Em.CreateEntity();
            float2 middle = new float2(apex.x, apex.z - 35f);
            Em.AddComponentData(e, new Core.Zoning.Building
            {
                Plot = new Core.Zoning.Rect2(middle, new float2(0f, 1f), new float2(10f, 20f)),
                Footprint = new Core.Zoning.Rect2(middle, new float2(0f, 1f), new float2(6f, 5f)),
                Floors = 2, GroundFloorHeight = 3f, UpperFloorHeight = 3f, HousingArea = 200f, Homes = 2,
            });
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            UtilityConsumer c = Em.GetComponentData<UtilityConsumer>(e);
            Assert.That(c.HasFront, Is.True);
            Assert.That(math.abs(c.Front.z - (-100f)), Is.GreaterThan(UtilitySystem.ServiceReach),
                "the straight line between the junctions is beyond reach of its front: only the curve can serve it");

            Hours(1, Dry);
            Assert.That(Em.GetComponentData<UtilityService>(e).Water, Is.Not.EqualTo(WaterService.NotConnected),
                "the main follows the street's curve to its door");
        }

        [Test]
        public void TelephoneLinesCarryDslAndAMastOrTransmitterNearbyDoesBetter()
        {
            Town();
            TelephoneLine();
            Entity flats = Flats(new float2(50f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Hours(1, Dry);
            UtilityService s = Em.GetComponentData<UtilityService>(flats);
            Assert.That(s.Copper, Is.EqualTo(PowerService.On), "a pair from the exchange");
            Assert.That(s.Data, Is.EqualTo(TelecomTechnology.Vdsl), "close enough to the exchange for VDSL");
            Assert.That(s.DataKbps, Is.InRange(50_000L, 100_000L));
            Assert.That(s.Television, Is.EqualTo(TelecomTechnology.Iptv), "and television over it");
            Assert.That(UtilityStatus.Telecom.OnCopper, Is.EqualTo(1));

            var mast = new PlaceUtilityFacilityCommand("radio.small_cell", new float3(80, 0, 40), 0f, editor: true);
            Apply(mast);
            Assume.That(mast.Placed, Is.Not.EqualTo(Entity.Null), mast.Reason);
            Apply(new PlaceUtilityFacilityCommand("radio.tv_transmitter", new float3(-300, 0, -300), 0f, editor: true));
            Hours(1, Dry);
            s = Em.GetComponentData<UtilityService>(flats);
            Assert.That(s.Data, Is.EqualTo(TelecomTechnology.Nr), "a 5G small cell next door beats the old line");
            Assert.That(s.BroadbandShort, Is.False);
            Assert.That(s.Television, Is.EqualTo(TelecomTechnology.DigitalTv));
        }

        [Test]
        public void TechnologyNotYetInServiceCannotBeBuilt()
        {
            EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = q.GetSingleton<SimClock>();
            clock.CalendarMs = GameCalendar.ToMilliseconds(2005, 6, 1, 12);
            q.SetSingleton(clock);
            q.Dispose();

            var cell = new PlaceUtilityFacilityCommand("radio.small_cell", new float3(0, 0, 0));
            Apply(cell);
            Assert.That(cell.Placed, Is.EqualTo(Entity.Null), "no small cells before 4G");
            var mast = new PlaceUtilityFacilityCommand("radio.cell_mast", new float3(200, 0, 200));
            Apply(mast);
            Assert.That(mast.Placed, Is.Not.EqualTo(Entity.Null), mast.Reason);
            Assert.That(UtilityEditor.CheckLine(Em, UtilityCatalog.Line("fibre.cable_96"), new float3(0, 0, 0), new float3(100, 0, 0), false),
                Is.Not.Null, "fibre to the home comes in 2007 by default");
        }

        [Test]
        public void FinishedBuildingsAreConnectedAndADarkStreetIsFeltByItsPeople()
        {
            Town();
            Entity flats = Flats(new float2(50f, 20f));
            Entity site = Flats(new float2(-50f, 20f));
            Em.AddComponentData(site, new Core.Zoning.UnderConstruction());
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Assert.That(Em.HasComponent<UtilityConsumer>(flats), Is.True, "a finished building asks for power and water");
            Assert.That(Em.GetComponentData<UtilityConsumer>(flats).Units, Is.EqualTo(12));
            Assert.That(Em.HasComponent<UtilityConsumer>(site), Is.False, "a building site asks for nothing yet");

            Hours(3, Dry);
            UtilityService s = Em.GetComponentData<UtilityService>(flats);
            Assert.That(s.HasWater, Is.True, "the water main under its street reaches it");
            Assert.That(s.Power, Is.EqualTo(PowerService.NotConnected), "no electricity in this town");
            Assert.That(SanitationSession.Field.Level(50f, 20f, Nuisance.PowerCut), Is.GreaterThan(900), "and its people feel it");
            Assert.That(SanitationSession.Field.Level(50f, 20f, Nuisance.WaterCut), Is.Zero);
            Assert.That(SanitationSession.Field.HazardsAt(50f, 20f).QualityPenalty, Is.GreaterThan(20));
        }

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
        public void JunctionsFloodWithTheirStreetsAndCloseTheTurnsThroughThem()
        {
            var lanes = m_World.CreateSystemManaged<LaneNetworkSystem>();
            var traffic = m_World.CreateSystemManaged<TrafficSystem>();
            Town();
            Entity centre = RoadNetworkEditor.FindNode(Em, float3.zero, 2f);
            Assume.That(centre, Is.Not.EqualTo(Entity.Null));
            lanes.Update();
            traffic.Update();
            TrafficSim sim = traffic.Sim;
            Assert.That(sim.Network.WetJunctions, Is.Zero);

            Hours(5, Cloudburst);
            traffic.Update();
            Assert.That(StreetWater.JunctionDepthMmOf(centre), Is.GreaterThanOrEqualTo(StreetFlooding.WadeLimitMm(Wader.Car)),
                "on flat ground the crossing is as deep as its streets");
            Assert.That(sim.Network.WetJunctions, Is.GreaterThan(0));

            int closedTurns = 0;
            foreach (Turn turn in sim.Network.Turns)
            {
                if (!turn.IsWalking && sim.Network.IsFloodedFor(sim.Network.Lanes.Count + turn.Id, TravelMode.Car))
                {
                    closedTurns++;
                }
            }

            Assert.That(closedTurns, Is.GreaterThan(0), "cars cannot turn through a flooded junction");

            Hours(72, Dry);
            traffic.Update();
            Assert.That(StreetWater.JunctionDepthMmOf(centre), Is.LessThan(StreetFlooding.DampMm));
        }

        [Test]
        public void RoofWaterOfAFloodedBuildingRunsOntoItsStreet()
        {
            Town();
            Flats(new float2(50f, 20f));
            Flats(new float2(30f, 20f));
            Flats(new float2(70f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Hours(1, Cloudburst);
            Assert.That(UtilityStatus.FloodedBuildings, Is.EqualTo(3), "no drains: the rain gets in");

            // The town is symmetric but for the flats along the street at x = 50.
            long withRoofs = StreetWater.DepthUmOf(StreetAt(new float3(50, 0, 0)));
            long without = StreetWater.DepthUmOf(StreetAt(new float3(-50, 0, 0)));
            Assert.That(withRoofs, Is.GreaterThan(without));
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
            int junction = StreetWater.JunctionDepthMmOf(RoadNetworkEditor.FindNode(Em, float3.zero, 2f));
            int level = SanitationSession.Field.Level(50, 0, Nuisance.Flooding);
            Assert.That(depth, Is.GreaterThan(0));
            Assert.That(junction, Is.GreaterThan(0));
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
            Assert.That(StreetWater.JunctionDepthMmOf(RoadNetworkEditor.FindNode(loaded.EntityManager, float3.zero, 2f)), Is.EqualTo(junction));
            Assert.That(SanitationSession.Field.Level(50, 0, Nuisance.Flooding), Is.EqualTo(level));
        }

        [Test]
        public void AFloodDamagesTheHomesAndStreetsItGetsIntoAndRepairsRunOnAfterIt()
        {
            Town();
            Entity flats = Flats(new float2(50f, 20f));
            m_World.GetOrCreateSystemManaged<BuildingConsumerSystem>().Update();
            Entity street = StreetAt(new float3(50, 0, 0));
            Hours(5, Cloudburst);
            Assume.That(StreetWater.DepthMmOf(street), Is.GreaterThan(FloodDamage.DoorstepMm), "the street floods over the doorsteps");

            Assert.That(FloodDamageSession.TryGetBuilding(flats, out FloodDamageRecord home), Is.True, "the water got in");
            Assert.That(home.ChargedCents, Is.GreaterThan(0));
            Assert.That(home.Wet, Is.True);
            Assert.That(FloodDamageSession.Roads.ContainsKey(street), Is.True);
            Assert.That(FloodDamageSession.Active, Is.True);
            FloodLosses flood = FloodDamageSession.Event;
            Assert.That(flood.Buildings, Is.EqualTo(1));
            Assert.That(flood.Streets, Is.GreaterThan(0));
            Assert.That(flood.CityCents, Is.GreaterThan(0), "the city repairs its streets");
            Assert.That(flood.UnpaidCents, Is.EqualTo(home.ChargedCents), "nobody lives in the flats yet");

            // However long it rains, the flats are charged once, for the deepest water that got in (12 m by 10 m).
            Hours(1, Cloudburst);
            Assert.That(FloodDamageSession.TryGetBuilding(flats, out home), Is.True);
            Assert.That(home.ChargedCents, Is.EqualTo(FloodDamage.CostCents(DamageUse.Homes, 120, home.ChargedDepthMm)));

            // Three dry days: the water is gone, the repairs go on.
            Hours(72, Dry);
            Assert.That(FloodDamageSession.Active, Is.False, "the flood is over");
            Assert.That(FloodDamageSession.TryGetBuilding(flats, out home), Is.True);
            Assert.That(home.Wet, Is.False);
            Assert.That(FloodDamageSession.RepairPermille(flats, UtilityStatus.SolvedAtMs), Is.GreaterThan(0));
            Assert.That(FloodDamageSession.Total.TotalCents, Is.EqualTo(FloodDamageSession.Event.TotalCents));
        }
    }
}
