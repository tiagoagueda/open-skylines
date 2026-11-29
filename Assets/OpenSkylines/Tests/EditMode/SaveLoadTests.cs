using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Rules;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Setup;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Terrain.Layers;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Core.Zoning;
using OpenSkylines.Presentation.Cameras;
using OpenSkylines.Simulation;
using OpenSkylines.Simulation.Assets;
using OpenSkylines.Simulation.Roads;
using OpenSkylines.Simulation.Sky;
using OpenSkylines.Simulation.Traffic;
using OpenSkylines.Simulation.Transport;
using OpenSkylines.Simulation.Zoning;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    public class SaveLoadTests
    {
        readonly List<World> m_Worlds = new List<World>();

        [SetUp]
        public void SetUp()
        {
            CommandQueue.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.IsScenarioEditor = false;
            GameSession.TerraformSpent = 0;
            OpenSkylines.Core.People.CityMarkets.Reset();
            MapDefinition definition = MapDefinition.Create(2048f, 2048f, 8f);
            MapSession.Open(new TerrainMap(definition, new ProceduralHeightSource(ProceduralSettings.Default(3))), "Test hills");
            ZoneCatalog.Set(new[] { Blocks }, new ConstructionRules());
            PlotService.Clear();
            PoliticsSession.Reset();
            TransportRules.Current = null;

            // A bench the scripted actions place by hand (placed assets).
            m_Props = ModPackage.FromMemory("id = \"test.props\"\nname = \"Test props\"\nversion = \"1.0.0\"\n", new Dictionary<string, string>
            {
                ["assets/bench/asset.toml"] = "id = \"bench\"\ntype = \"prop\"\nmodel = \"model.glb\"\nwidth_m = 1.8\ndepth_m = 0.6\nheight_m = 0.9\n",
                ["assets/bench/model.glb"] = "glb",
            });
            var errors = new List<string>();
            AssetCatalog.Use(AssetCatalog.Build(new[] { m_Props }, errors));
            Assert.That(errors, Is.Empty, string.Join("\n", errors));
        }

        ModPackage m_Props;

        /// <summary>A mixed zone, so buildings get business premises as well as homes.</summary>
        static readonly ZoneRules Blocks = new ZoneRules
        {
            Index = 0,
            Id = "blocks",
            Name = "Blocks",
            Group = "mixed",
            PlanClasses = new[] { LandUse.Residential, LandUse.Commercial },
            MaxHeight = 35f,
            MaxFloorAreaRatio = 3f,
            MaxSiteCoverage = 0.8f,
            FrontSetback = 0f,
            SideSetback = 0f,
            RearSetback = 4f,
            MinFrontage = 12f,
            MaxFrontage = 20f,
            MinDepth = 20f,
            MaxDepth = 35f,
            Uses = new[] { new UseShare(BuildingUse.Housing, 0, 900), new UseShare(BuildingUse.Shops, 0, 600), new UseShare(BuildingUse.Offices, 0, 600) },
            ParkingPerHome = 1f,
            ParkingPer100m2Shops = 2f,
            ParkingPer100m2Offices = 1.5f,
        };

        [TearDown]
        public void TearDown()
        {
            CommandQueue.Clear();
            MapSession.Close();
            foreach (World w in m_Worlds) w.Dispose();
            m_Worlds.Clear();
            GameSetup.Current = new GameSetup();
            GameSession.TerraformSpent = 0;
            ZoneCatalog.Clear();
            PlotService.Clear();
            PoliticsSession.Reset();
            TransportRules.Current = null;
            AssetCatalog.Use(null);
            m_Props?.Dispose();
            m_Props = null;
        }

        /// <summary>A world with the clock, the command systems, traffic, transit and the weather, ticked by hand.</summary>
        sealed class Sim
        {
            public World World;
            public SystemHandle Clock;
            public ApplyCommandsSystem Apply;
            public LaneNetworkSystem Lanes;
            public TrafficSystem Traffic;
            public TransportSystem Transport;
            public WeatherSystem Weather;
            public EntityManager Em => World.EntityManager;

            public void Tick()
            {
                Apply.Update();
                // Roads open as they are built: the bus line and the traffic need them (road works, #152, have RoadWorksTests).
                RoadWorksSystem.FinishAll(Em);
                Lanes.Update();
                Traffic.Update();
                Transport.Update();
                Weather.Update();
                Clock.Update(World.Unmanaged);
            }

            public ulong CurrentTick
            {
                get
                {
                    using EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
                    return q.GetSingleton<SimClock>().Tick;
                }
            }
        }

        Sim NewSim()
        {
            var world = new World("Save test " + m_Worlds.Count);
            m_Worlds.Add(world);
            return new Sim
            {
                World = world,
                Clock = world.CreateSystem<SimClockSystem>(),
                Apply = world.CreateSystemManaged<ApplyCommandsSystem>(),
                Lanes = world.CreateSystemManaged<LaneNetworkSystem>(),
                Traffic = world.CreateSystemManaged<TrafficSystem>(),
                Transport = world.CreateSystemManaged<TransportSystem>(),
                Weather = world.CreateSystemManaged<WeatherSystem>(),
            };
        }

        /// <summary>Player actions keyed by the tick they are given on, the same for every run.</summary>
        static void PlayerActions(ulong tick)
        {
            switch (tick)
            {
                case 2:
                    CommandQueue.Enqueue(BuildRoadCommand.Straight(new float3(-300, 0, 0), new float3(300, 0, 0)));
                    break;
                case 3:
                    CommandQueue.Enqueue(new AddStubHomesAndJobsCommand(80, 40));
                    // Transit: a depot and two stops on the west half of the first road (the east half is bulldozed at 21).
                    CommandQueue.Enqueue(new PlaceTransportFacilityCommand("bus.depot", BusDepot, math.PI, 0, editor: false));
                    foreach (float3 stop in BusStops) CommandQueue.Enqueue(new PlaceTransportFacilityCommand("bus.stop", stop, 0f, 0, editor: false));
                    // Rule state: a scenario that locks the metro and rail.
                    CommandQueue.Enqueue(new BeginRulesCommand(UnlockMode.ScenarioUnlocks, new[] { Features.Metro, Features.Rail }));
                    break;
                case 4:
                    CommandQueue.Enqueue(new SettleHouseholdsCommand(10));
                    CommandQueue.Enqueue(new UnlockFeatureCommand(Features.Metro, "Metro unlocked"));
                    CommandQueue.Enqueue(new ObjectiveResultCommand("population_5000", false, ScenarioOutcome.Running));
                    CommandQueue.Enqueue(new SetTaxRateCommand("property_residential", 55, 10, 200, approved: true));
                    break;
                case 5:
                    CommandQueue.Enqueue(BuildRoadCommand.Straight(new float3(0, 0, -300), new float3(0, 0, 300)));
                    break;
                // Zoning: plan and zone along the south road, start building sites, demolish one part-built.
                case 6:
                    CommandQueue.Enqueue(new ChangeLandUsePlanCommand(new float2(0, -150), 120, LandUse.Residential, PlanAuthority.Politics, false));
                    // A bus line opened as the scenario editor (past politics): its first bus leaves the depot at once.
                    CommandQueue.Enqueue(new AddBusLineCommand(BusDepot, BusStops, 2, 15f, editor: true));
                    break;
                case 7:
                    CommandQueue.Enqueue(new PaintZoneCommand(new float2(0, -150), 120, "blocks"));
                    // Junction settings: lights at the crossroads, a zebra crossing on its south arm.
                    CommandQueue.Enqueue(new SetJunctionCommand(float3.zero, new OpenSkylines.Core.Roads.Lanes.JunctionSettings
                    {
                        Override = true, Control = OpenSkylines.Core.Roads.Lanes.IntersectionControl.Signal, GreenMs = 20_000, OffsetMs = -1,
                        TransitPriority = OpenSkylines.Core.Traffic.TransitPrioritySetting.TramsAndBuses, // #430: saved with the junction
                    }));
                    CommandQueue.Enqueue(new SetJunctionArmCommand(float3.zero, new float3(0, 0, -100),
                        new OpenSkylines.Core.Roads.Lanes.ArmSettings { Crossing = OpenSkylines.Core.Roads.Lanes.CrossingRule.Marked }));
                    break;
                case 8:
                    foreach (float2 p in ZonedSites) CommandQueue.Enqueue(new PlaceBuildingCommand(p));
                    // Utilities: an outside power connection and a line from it; placed assets: two benches.
                    CommandQueue.Enqueue(new PlaceUtilityFacilityCommand("power.grid_mv", new float3(-250, 0, -250), 0f, editor: true));
                    CommandQueue.Enqueue(new BuildUtilityLineCommand("power.mv_overhead", new float3(-250, 0, -250), new float3(-250, 0, -160), editor: true));
                    CommandQueue.Enqueue(new PlaceAssetsCommand("test.props/bench", Benches, new[] { 0f, 90f }));
                    break;
                case 10:
                    CommandQueue.Enqueue(new DemolishBuildingCommand(ZonedSites[1]));
                    // While politics runs (the round-trip test), both wait for the assembly's vote: pending at the save.
                    CommandQueue.Enqueue(new AddBusLineCommand(BusDepot, new[] { BusStops[1], BusStops[0] }, 1));
                    CommandQueue.Enqueue(new SetTaxRateCommand("property_residential", 60, 10, 200));
                    // Weather: rain forced for six hours.
                    CommandQueue.Enqueue(new SetWeatherCommand(WeatherOverride.Rain, 6));
                    break;
                case 11:
                    // Traffic on the roads, leaving over the next minutes: some on the move or waiting to leave at the save.
                    CommandQueue.Enqueue(new AddRandomTripsCommand(300));
                    break;
                case 31:
                    CommandQueue.Enqueue(new PlaceBuildingCommand(new float2(-24, -200)));
                    CommandQueue.Enqueue(new PlaceBuildingCommand(new float2(24, -100)));
                    break;
                case 34:
                    CommandQueue.Enqueue(new DemolishBuildingCommand(ZonedSites[2]));
                    break;
                case 9:
                    CommandQueue.Enqueue(new SetCalendarPaceCommand(CalendarPace.WeekPerHour));
                    break;
                case 14:
                    CommandQueue.Enqueue(new TerraformCommand(new TerraformBrush
                    {
                        Centre = new float2(200, 200), Radius = 40, Strength = 2, Operation = TerraformOperation.Raise,
                    }, TerraformContext.ScenarioEditor));
                    break;
                case 21:
                    CommandQueue.Enqueue(new BulldozeRoadCommand(new float3(150, 0, 0)));
                    break;
                case 23:
                    // After the save: households settled into the loaded homes get the same ids as in the original.
                    CommandQueue.Enqueue(new SettleHouseholdsCommand(6));
                    CommandQueue.Enqueue(new RemovePlacedAssetsCommand(Benches[0], 1f));
                    CommandQueue.Enqueue(new UnlockFeatureCommand(Features.Rail));
                    break;
                case 25:
                    // After the save: one more bus on the running line.
                    CommandQueue.Enqueue(new SetBusLineBusesCommand(1, 3));
                    break;
                case 26:
                    CommandQueue.Enqueue(new BuildRoadCommand(new Bezier3(
                        new float3(-200, 0, 150), new float3(-50, 0, 260), new float3(100, 0, 260), new float3(250, 0, 150))));
                    break;
            }
        }

        /// <summary>Points on the plots beside the south road where <see cref="PlayerActions"/> starts buildings.</summary>
        static readonly float2[] ZonedSites = { new float2(-24, -150), new float2(24, -150), new float2(-24, -120), new float2(24, -200) };

        /// <summary>The bus depot north of the first road, its gate facing it, and two stops on either side of the road.</summary>
        static readonly float3 BusDepot = new float3(-150, 0, 60);
        static readonly float3[] BusStops = { new float3(-250, 0, 15), new float3(-50, 0, -15) };

        /// <summary>Where <see cref="PlayerActions"/> places benches by hand.</summary>
        static readonly float2[] Benches = { new float2(250, -250), new float2(254, -250) };

        static void Run(Sim sim, ulong untilTick)
        {
            while (sim.CurrentTick < untilTick)
            {
                PlayerActions(sim.CurrentTick);
                sim.Tick();
            }
        }

        static byte[] ToBytes(SaveFile file)
        {
            using var stream = new MemoryStream();
            file.Write(stream);
            return stream.ToArray();
        }

        static SaveFile FromBytes(byte[] bytes) => SaveFile.Read(new MemoryStream(bytes));

        static SaveFile Capture(Sim sim)
        {
            var warnings = new List<string>();
            var file = new SaveFile { Header = new SaveHeader { Title = "Test" } };
            file.Chunks = WorldSaver.Capture(sim.Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            return file;
        }

        [Test]
        public void TheBuiltInSectionsAreFound()
        {
            var ids = new List<string>();
            foreach (SaveSection s in SaveRegistry.Sections) ids.Add(s.Id);
            Assert.That(ids, Is.SupersetOf(new[] { "core.map", "core.clock", "core.game", "core.roads" }));
            Assert.That(ids.IndexOf("core.map"), Is.LessThan(ids.IndexOf("core.roads")), "the map is read before the networks");
        }

        [Test]
        public void SaveLoadAndRunGivesTheSameStateAsRunningOn()
        {
            const ulong saveAt = 12, end = 60;

            // Politics runs, with the assembly voting on transit lines and taxes, so the player's line
            // and tax change at tick 10 are proposals still open at the save (politics and their payloads).
            // What the actions reach, by section: core.* (map, clock, game, roads, junctions, notifications),
            // zoning.buildings, people, traffic, transport.facilities, transport.runs (a bus on its way, no
            // riders: no TransitDemandSystem here), rules.state, politics, utilities.networks, placed assets
            // and sky.weather. Not reached from commands here, so saved as they start: core.tunnels (no hill
            // the test can count on; UndergroundTests), core.roadworks (roads open as built here; RoadWorksTests), core.modal-filters (no filter put; ModalFilterTests), governance (PendingDecisionsSaveTests), economy.world
            // (no economy runs; EconomyModelTests), utilities.groundwater, utilities.sanitation and utilities.flooddamage (their systems do not run),
            // camera.bookmarks (TheTimelineAndCameraBookmarksComeBack). See docs/SAVES.md.
            var politicalRules = new SimpleRules();
            politicalRules.Approvals[Decisions.TransitLine] = new ApprovalRule { By = Approver.Body, BodyId = "assembly" };
            long politicsStart = GameCalendar.ToMilliseconds(2026, 1, 1);
            PoliticsSession.Services.Voters = new StubVoters { Count = () => 400, Seed = 5 };
            PoliticsSession.Start(politicalRules, 42, politicsStart).StepDay(politicsStart);

            // The reference run: play to the end without stopping.
            Sim a = NewSim();
            Run(a, saveAt);
            Assert.That(TransportSystem.Of(a.World).Buses.Running, Is.GreaterThan(0), "a bus is on its way at the save");
            Assert.That(PoliticsSession.Current.Proposals.Count(p => p.IsOpen && (p.Payload is AddBusLineCommand || p.Payload is SetTaxRateCommand)),
                Is.EqualTo(2), "the line and the tax change wait for the vote");
            Assert.That(RulesStateAccess.IsUnlocked(a.Em, Features.Metro) && !RulesStateAccess.IsUnlocked(a.Em, Features.Rail), "the scenario's unlocks");
            Assert.That(Count<UtilityFacility>(a.Em), Is.GreaterThan(0), "a utility facility");
            Assert.That(PlacedAssets.All(a.Em).Count, Is.EqualTo(2), "benches placed by hand");
            using (EntityQuery weather = a.Em.CreateEntityQuery(typeof(WeatherNow)))
            {
                Assert.That(weather.GetSingleton<WeatherNow>().State.Override, Is.EqualTo(WeatherOverride.Rain), "rain forced at the save");
            }

            byte[] saved = ToBytes(Capture(a));
            ulong hashAtSave = WorldSaver.StateHash(a.Em);
            Run(a, end);
            ulong expected = WorldSaver.StateHash(a.Em);
            int roads = Count<RoadSegment>(a.Em);
            int households = Count<OpenSkylines.Core.People.Household>(a.Em);
            Assert.That(households, Is.GreaterThan(10), "households settled before and after the save");
            Assert.That(roads, Is.GreaterThan(2), "the scripted actions built roads");
            Assert.That(MapSession.Current.DeltaTileCount, Is.GreaterThan(0), "and changed layer 1");
            Assert.That(TrafficSystem.Of(a.World).Agents.Count, Is.GreaterThan(100), "and sent traffic onto the roads");
            Assert.That(Count<Building>(a.Em), Is.GreaterThan(0), "and zoned and built");
            int running = TransportSystem.Of(a.World).Buses.Running;

            // Load the save into a fresh world and play the same actions on. Politics is a new game's
            // first, and is rebuilt from the save as PoliticsSystem does on the first tick.
            PoliticsSession.EndGame();
            Sim b = NewSim();
            var warnings = new List<string>();
            SaveFile file = FromBytes(saved);
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Assert.That(PoliticsSession.PendingLoad, Is.Not.Null);
            PoliticsSession.Start(politicalRules, 42, politicsStart);
            Assert.That(PoliticsSession.Current.Proposals.Count(p => p.IsOpen && (p.Payload is AddBusLineCommand || p.Payload is SetTaxRateCommand)), Is.EqualTo(2),
                "the proposals came back with their commands");
            Assert.That(b.CurrentTick, Is.EqualTo(saveAt));
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(hashAtSave), "the loaded world is the saved one");

            Run(b, end);
            Assert.That(WorldSaver.StateHash(b.Em), Is.EqualTo(expected), "the loaded game went on exactly like the original");
            Assert.That(Count<RoadSegment>(b.Em), Is.EqualTo(roads));
            Assert.That(Count<OpenSkylines.Core.People.Household>(b.Em), Is.EqualTo(households));
            Assert.That(TransportSystem.Of(b.World).Buses.Running, Is.EqualTo(running));
        }

        [Test]
        public void SavingALoadedGameGivesTheSameBytes()
        {
            Sim a = NewSim();
            Run(a, 40);
            SaveFile first = Capture(a);

            Sim b = NewSim();
            WorldSaver.Restore(b.Em, FromBytes(ToBytes(first)).Chunks, SaveRegistry.Sections, new List<string>());
            SaveFile second = Capture(b);

            Assert.That(second.Chunks.Count, Is.EqualTo(first.Chunks.Count));
            for (int i = 0; i < first.Chunks.Count; i++)
            {
                Assert.That(second.Chunks[i].Id, Is.EqualTo(first.Chunks[i].Id));
                Assert.That(second.Chunks[i].Data, Is.EqualTo(first.Chunks[i].Data), first.Chunks[i].Id);
            }
        }

        [Test]
        public void ClockSeedPaceAndSetupComeBack()
        {
            Sim a = NewSim();
            GameSetup.Current.Cheats = Cheats.UnlimitedMoney;
            GameSetup.Current.Seed = 77;
            GameSetup.Current.EnabledMods = new[] { "someone.props" };
            Run(a, 20);
            GameSession.TerraformSpent = 1234.5; // after the run: building roads spends on grading
            using EntityQuery qa = a.Em.CreateEntityQuery(typeof(SimClock));
            SimClock before = qa.GetSingleton<SimClock>();
            SaveFile file = Capture(a);

            GameSetup.Current = new GameSetup();
            GameSession.TerraformSpent = 0;
            Sim b = NewSim();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());
            using EntityQuery qb = b.Em.CreateEntityQuery(typeof(SimClock));
            SimClock after = qb.GetSingleton<SimClock>();

            Assert.That(after.Tick, Is.EqualTo(before.Tick));
            Assert.That(after.CalendarMs, Is.EqualTo(before.CalendarMs));
            Assert.That(after.PreviousCalendarMs, Is.EqualTo(before.PreviousCalendarMs));
            Assert.That(after.Pace, Is.EqualTo(CalendarPace.WeekPerHour));
            Assert.That(after.WorldSeed, Is.EqualTo(before.WorldSeed));
            // The random streams are derived from the seed and the tick, so they continue unchanged.
            Assert.That(SimRandom.ForTick(after.WorldSeed, 5, after.Tick).NextUInt(),
                Is.EqualTo(SimRandom.ForTick(before.WorldSeed, 5, before.Tick).NextUInt()));
            Assert.That(GameSetup.Current.Cheats, Is.EqualTo(Cheats.UnlimitedMoney));
            Assert.That(GameSetup.Current.Seed, Is.EqualTo(77u));
            Assert.That(GameSetup.Current.EnabledMods, Is.EqualTo(new[] { "someone.props" }));
            Assert.That(GameSession.TerraformSpent, Is.EqualTo(1234.5));
        }

        [Test]
        public void RoadReferencesSurviveALoad()
        {
            Sim a = NewSim();
            Run(a, 10);
            SaveFile file = Capture(a);
            Sim b = NewSim();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());

            using EntityQuery q = b.Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> segments = q.ToEntityArray(Allocator.Temp);
            Assert.That(segments.Length, Is.GreaterThan(0));
            foreach (Entity s in segments)
            {
                RoadSegment seg = b.Em.GetComponentData<RoadSegment>(s);
                Assert.That(b.Em.HasComponent<RoadNode>(seg.Start) && b.Em.HasComponent<RoadNode>(seg.End));
                Assert.That(math.distance(b.Em.GetComponentData<RoadNode>(seg.Start).Position, seg.Curve.A), Is.LessThan(0.01f));
                bool listed = false;
                foreach (NodeSegment ns in b.Em.GetBuffer<NodeSegment>(seg.Start)) listed |= ns.Segment == s;
                Assert.That(listed, "the start node lists the segment");
            }
        }

        [Test]
        public void ZonedBuildingsAndTheirSitesComeBackWithTheirStagesAndTimers()
        {
            Sim a = NewSim();
            Run(a, 12);
            Dictionary<ulong, Entity> before = BuildingsById(a.Em);
            Assert.That(before.Count, Is.GreaterThanOrEqualTo(2), "the scripted actions started buildings");
            Assert.That(Count<UnderConstruction>(a.Em), Is.GreaterThan(0), "one is being built");
            Assert.That(Count<UnderDemolition>(a.Em), Is.GreaterThan(0), "one is coming down");

            // A redevelopment's plan for the cleared plot comes back too (issue #259).
            foreach (Entity e in before.Values)
            {
                if (!a.Em.HasComponent<UnderDemolition>(e)) continue;
                UnderDemolition work = a.Em.GetComponentData<UnderDemolition>(e);
                work.RedevelopZone = 1;
                work.RedevelopFromFloorArea = 123.5f;
                a.Em.SetComponentData(e, work);
                break;
            }

            // A firm in a building's premises and an outage there come back too.
            Entity site = Entity.Null;
            foreach (Entity e in before.Values)
            {
                if (a.Em.HasComponent<UnderConstruction>(e)) site = e;
            }

            if (!a.Em.HasComponent<FirmSiteSlot>(site)) a.Em.AddComponentData(site, new FirmSiteSlot { Id = 1000 });
            FirmSiteSlot slot = a.Em.GetComponentData<FirmSiteSlot>(site);
            slot.FirmId = 5;
            a.Em.SetComponentData(site, slot);
            if (!a.Em.HasComponent<UtilityService>(site)) a.Em.AddComponent<UtilityService>(site);
            a.Em.SetComponentData(site, new UtilityService { PowerOutageSinceMs = 123456, WaterOutageSinceMs = 654321, SewageOutageSinceMs = 7 });
            var hookup = new HookupState { Ever = HookupNetworks.Power, Warned = HookupNetworks.Water, Seen = true, SinceMs = 424242 };
            if (!a.Em.HasComponent<UtilityHookup>(site)) a.Em.AddComponent<UtilityHookup>(site);
            a.Em.SetComponentData(site, new UtilityHookup { State = hookup, Missing = HookupNetworks.Water });
            using EntityQuery qa = a.Em.CreateEntityQuery(typeof(BuildingRegistry));
            BuildingRegistry registry = qa.GetSingleton<BuildingRegistry>();
            SaveFile file = FromBytes(ToBytes(Capture(a)));

            Sim b = NewSim();
            var warnings = new List<string>();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, warnings);
            Assert.That(warnings, Is.Empty);
            Dictionary<ulong, Entity> after = BuildingsById(b.Em);
            Assert.That(after.Keys, Is.EquivalentTo(before.Keys), "the same buildings, under the same ids");
            foreach (KeyValuePair<ulong, Entity> pair in before)
            {
                Entity was = pair.Value, now = after[pair.Key];
                Assert.That(b.Em.GetComponentData<Building>(now), Is.EqualTo(a.Em.GetComponentData<Building>(was)), "plot, asset, uses and storeys");
                Assert.That(b.Em.HasComponent<UnderConstruction>(now), Is.EqualTo(a.Em.HasComponent<UnderConstruction>(was)));
                if (a.Em.HasComponent<UnderConstruction>(was))
                {
                    Assert.That(b.Em.GetComponentData<UnderConstruction>(now), Is.EqualTo(a.Em.GetComponentData<UnderConstruction>(was)), "the building site's timers");
                }

                Assert.That(b.Em.HasComponent<UnderDemolition>(now), Is.EqualTo(a.Em.HasComponent<UnderDemolition>(was)));
                if (a.Em.HasComponent<UnderDemolition>(was))
                {
                    Assert.That(b.Em.GetComponentData<UnderDemolition>(now), Is.EqualTo(a.Em.GetComponentData<UnderDemolition>(was)), "the demolition's timers and what stood");
                }

                Assert.That(b.Em.HasComponent<FirmSiteSlot>(now), Is.EqualTo(a.Em.HasComponent<FirmSiteSlot>(was)));
                if (a.Em.HasComponent<FirmSiteSlot>(was))
                {
                    Assert.That(b.Em.GetComponentData<FirmSiteSlot>(now), Is.EqualTo(a.Em.GetComponentData<FirmSiteSlot>(was)), "the premises keep their site id and firm");
                }
            }

            UtilityService service = b.Em.GetComponentData<UtilityService>(after[PersistentIds.Of(a.Em, site)]);
            Assert.That(service.PowerOutageSinceMs, Is.EqualTo(123456));
            Assert.That(service.WaterOutageSinceMs, Is.EqualTo(654321));
            Assert.That(service.SewageOutageSinceMs, Is.EqualTo(7));
            UtilityHookup hooked = b.Em.GetComponentData<UtilityHookup>(after[PersistentIds.Of(a.Em, site)]);
            Assert.That(hooked.State, Is.EqualTo(hookup), "which networks ever reached it, and what it was warned of");
            Assert.That(hooked.Missing, Is.EqualTo(HookupNetworks.None), "worked out again by the next solve");
            using EntityQuery qb = b.Em.CreateEntityQuery(typeof(BuildingRegistry));
            Assert.That(qb.GetSingleton<BuildingRegistry>(), Is.EqualTo(registry), "new premises get new site ids");
            PlotService.Get(b.Em, MapSession.Current);
            Assert.That(PlotService.OccupiedCount, Is.EqualTo(before.Count), "their plots stay taken");

            // A save made before buildings were saved opens with none.
            file.Chunks.RemoveAll(c => c.Id == "zoning.buildings");
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());
            Assert.That(Count<Building>(b.Em), Is.EqualTo(0));
        }

        static Dictionary<ulong, Entity> BuildingsById(EntityManager em)
        {
            var byId = new Dictionary<ulong, Entity>();
            using EntityQuery q = em.CreateEntityQuery(typeof(Building));
            using NativeArray<Entity> buildings = q.ToEntityArray(Allocator.Temp);
            foreach (Entity e in buildings)
            {
                Assert.That(em.HasComponent<PersistentId>(e), "a building gets its id when it is placed");
                byId[PersistentIds.Of(em, e)] = e;
            }

            return byId;
        }

        [Test]
        public void TheTimelineAndCameraBookmarksComeBack()
        {
            try
            {
                NotificationFeed.Clear();
                for (int i = 0; i < NotificationSaveSection.Kept + 5; i++)
                {
                    NotificationFeed.Post(1000 + i, NotificationArea.General, Importance.Info, "old " + i);
                }

                NotificationFeed.Post(5000, NotificationArea.Transport, Importance.Warning, "Line 3 suspended", "No trains on it",
                    new float3(10, 2, -30), "transport");
                string snoozed = NotificationFeed.KeyOf(NotificationFeed.Items[NotificationFeed.Items.Count - 1]);
                NotificationFeed.Snoozes.Snooze(snoozed, 5000); // issue #679: kept with the timeline
                CameraBookmarks.LoadSaved(null, null);
                CameraBookmarks.Save(2, new CameraView { Focus = new float3(100, 5, -200), Yaw = 45, Distance = 300, Tilt = -5 }, "Harbour");
                CameraBookmarks.Save(9, new CameraView { Focus = new float3(-1, 0, 1), Yaw = 0, Distance = 50, Tilt = 0 });

                Sim a = NewSim();
                Run(a, 2); // before the first scripted action, so nothing else is posted
                SaveFile file = FromBytes(ToBytes(Capture(a)));
                long nextId = NotificationFeed.NextId;
                long lastId = NotificationFeed.Items[NotificationFeed.Items.Count - 1].Id;

                NotificationFeed.Clear();
                CameraBookmarks.LoadSaved(null, null);
                Sim b = NewSim();
                var warnings = new List<string>();
                WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, warnings);
                Assert.That(warnings, Is.Empty);

                // The newest entries, each as it was.
                Assert.That(NotificationFeed.Items.Count, Is.EqualTo(NotificationSaveSection.Kept));
                Notification last = NotificationFeed.Items[NotificationFeed.Items.Count - 1];
                Assert.That(last.Id, Is.EqualTo(lastId));
                Assert.That(last.CalendarMs, Is.EqualTo(5000));
                Assert.That(last.Area, Is.EqualTo(NotificationArea.Transport));
                Assert.That(last.Importance, Is.EqualTo(Importance.Warning));
                Assert.That(last.Title, Is.EqualTo("Line 3 suspended"));
                Assert.That(last.Body, Is.EqualTo("No trains on it"));
                Assert.That(last.Location, Is.EqualTo(new float3(10, 2, -30)));
                Assert.That(last.Source, Is.EqualTo("transport"));
                Assert.That(NotificationFeed.Items[0].Title, Is.EqualTo("old 6"), "the oldest entries are dropped");
                Assert.That(NotificationFeed.Items[0].HasLocation, Is.False);
                Assert.That(NotificationFeed.NextId, Is.EqualTo(nextId), "ids keep increasing after a load");
                Assert.That(NotificationFeed.Snoozes.Until(snoozed), Is.EqualTo(5000 + NotificationSnoozes.DurationMs));
                Assert.That(NotificationFeed.IsSnoozed(last), Is.True);

                Assert.That(CameraBookmarks.TryGet(2, out CameraView harbour));
                Assert.That(harbour.Focus, Is.EqualTo(new float3(100, 5, -200)));
                Assert.That(harbour.Yaw, Is.EqualTo(45f));
                Assert.That(harbour.Distance, Is.EqualTo(300f));
                Assert.That(harbour.Tilt, Is.EqualTo(-5f));
                Assert.That(CameraBookmarks.NameOf(2), Is.EqualTo("Harbour"));
                Assert.That(CameraBookmarks.Has(9));
                Assert.That(CameraBookmarks.NameOf(9), Is.Null);
                Assert.That(CameraBookmarks.Has(1), Is.False);

                // A save made before either was saved still opens: no timeline, no bookmarks.
                file.Chunks.RemoveAll(c => c.Id == "core.notifications" || c.Id == "camera.bookmarks");
                WorldSaver.Restore(NewSim().Em, file.Chunks, SaveRegistry.Sections, warnings);
                Assert.That(warnings, Is.Empty);
                Assert.That(NotificationFeed.Items, Is.Empty);
                Assert.That(NotificationFeed.Snoozes.Count, Is.EqualTo(0));
                Assert.That(CameraBookmarks.Has(2), Is.False);
            }
            finally
            {
                NotificationFeed.Clear();
                CameraBookmarks.LoadSaved(null, null);
            }
        }

        [Test]
        public void LayerOneIsSavedAsADeltaAndLayerZeroIsReferenced()
        {
            Sim a = NewSim();
            Run(a, 16);
            float2 p = new float2(200, 200);
            float raised = MapSession.Current.HeightAt(p);
            float original = MapSession.Current.BaseHeightAt(p);
            Assert.That(raised - original, Is.GreaterThan(0.5f));
            SaveFile file = Capture(a);
            int mapBytes = file.Find("core.map").Data.Length;
            // The player's actions also change the land-use plan and zones (category layers), saved as changed tiles too.
            long categoryBytes = MapSession.Current.AllLayers.Sum(l => (long)l.OverrideTileCount * (CategoryLayer.Size * CategoryLayer.Size + 8));
            // Graded roads and pads also write the detail layer (issue #129): each tile its residuals and 9 bytes of header.
            long detailBytes = MapSession.Current.Detail.SortedTiles().Sum(t => (long)t.Residuals.Length * 4 + 9);
            Assert.That(mapBytes, Is.LessThan(MapSession.Current.DeltaTileCount * 256 * 256 * 4 + categoryBytes + detailBytes + 8192),
                "only the edited layer 1, detail and category tiles and a reference to layer 0");

            // Open the map again from the save alone: same ground.
            MapSession.Close();
            Sim b = NewSim();
            WorldSaver.Restore(b.Em, file.Chunks, SaveRegistry.Sections, new List<string>());
            Assert.That(MapSession.HasMap);
            Assert.That(MapSession.Current.HeightAt(p), Is.EqualTo(raised).Within(1e-4f));
            Assert.That(MapSession.Current.BaseHeightAt(p), Is.EqualTo(original).Within(1e-4f));
        }

        [Test]
        public void AMissingTileMapIsReportedAndAMovedOneIsFound()
        {
            string root = Path.Combine(Path.GetTempPath(), "os-save-map-" + System.Guid.NewGuid().ToString("N"));
            try
            {
                string folder = Path.Combine(root, "Flatland");
                MapDefinition definition = MapDefinition.Create(512f, 512f, 8f);
                MapStorage.WriteTiles(folder, "Flatland", definition, new FlatHeightSource(12f));
                MapSession.Open(MapStorage.Load(folder, out string name), name, folder);
                Sim a = NewSim();
                Run(a, 3);
                SaveFile file = Capture(a);

                var errors = new List<string>();
                Assert.That(MapSaveSection.Resolve(file, errors)?.Folder, Is.EqualTo(folder));

                Directory.Delete(folder, true);
                Assert.That(MapSaveSection.Resolve(file, errors), Is.Null);
                StringAssert.Contains("Flatland", string.Join(" ", errors));
            }
            finally
            {
                MapSession.Close();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        [Test]
        public void TheFileRoundTripsAndDamageIsCaught()
        {
            var file = new SaveFile
            {
                Header = new SaveHeader { Title = "Lisboa", MapName = "Lisbon", Tick = 99, CalendarMs = 123456, ModSet = "core.rules 1.0.0", RulesetId = "core.rules/default" },
            };
            file.Chunks.Add(new SaveChunk("a.one", 3, new byte[] { 1, 2, 3 }));
            file.Chunks.Add(new SaveChunk("b.two", 1, new byte[1000]));
            byte[] bytes = ToBytes(file);

            SaveFile back = FromBytes(bytes);
            Assert.That(back.Header.Title, Is.EqualTo("Lisboa"));
            Assert.That(back.Header.Tick, Is.EqualTo(99ul));
            Assert.That(back.Header.RulesetId, Is.EqualTo("core.rules/default"));
            Assert.That(back.Find("a.one").Version, Is.EqualTo(3));
            Assert.That(back.ContentHash(), Is.EqualTo(file.ContentHash()));

            string path = Path.Combine(Path.GetTempPath(), "os-header-test" + SaveFile.Extension);
            try
            {
                file.WriteFile(path);
                Assert.That(SaveFile.ReadHeader(path, out int format).MapName, Is.EqualTo("Lisbon"));
                Assert.That(format, Is.EqualTo(SaveFile.CurrentFormatVersion));
            }
            finally
            {
                File.Delete(path);
            }

            Assert.Throws<InvalidDataException>(() => FromBytes(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9 }));
            byte[] cut = new byte[bytes.Length - 20];
            System.Array.Copy(bytes, cut, cut.Length);
            Assert.Throws<InvalidDataException>(() => FromBytes(cut));
        }

        sealed class Counter : SaveSection
        {
            public int Value;
            public int Layout = 2;
            public override string Id => "test.counter";
            public override int Version => Layout;

            public override void Write(SaveWriter w)
            {
                if (Layout == 1) w.Out.Write((short)Value);
                else w.Out.Write(Value);
            }

            public override void Read(SaveReader r) => Value = r.Version == 1 ? r.In.ReadInt16() : r.In.ReadInt32();
            public override void ReadMissing(SaveReader r) => Value = -1;
        }

        [Test]
        public void SectionsAreMigratedOrReadTheirOldLayout()
        {
            Sim a = NewSim();
            var old = new Counter { Value = 300, Layout = 1 };
            List<SaveChunk> chunks = WorldSaver.Capture(a.Em, new SaveSection[] { old }, new List<string>());

            // Without a step, the section reads version 1 itself.
            var current = new Counter();
            WorldSaver.Restore(NewSim().Em, chunks, new SaveSection[] { current }, new List<string>());
            Assert.That(current.Value, Is.EqualTo(300));

            // With a step, the bytes are upgraded first and the section sees version 2.
            using (SaveMigrations.RegisterSection("test.counter", 1, bytes =>
                   {
                       int v = System.BitConverter.ToInt16(bytes, 0) * 2;
                       return System.BitConverter.GetBytes(v);
                   }))
            {
                current = new Counter();
                WorldSaver.Restore(NewSim().Em, chunks, new SaveSection[] { current }, new List<string>());
                Assert.That(current.Value, Is.EqualTo(600));
            }

            // A save without the section: the section starts fresh.
            current = new Counter();
            WorldSaver.Restore(NewSim().Em, new List<SaveChunk>(), new SaveSection[] { current }, new List<string>());
            Assert.That(current.Value, Is.EqualTo(-1));

            // A section newer than the game is refused, and nothing is touched.
            var newer = new List<SaveChunk> { new SaveChunk("test.counter", 9, new byte[4]) };
            Assert.Throws<InvalidDataException>(() => WorldSaver.Restore(NewSim().Em, newer, new SaveSection[] { new Counter() }, new List<string>()));

            // Data for a section this game does not have is left out with a warning.
            var warnings = new List<string>();
            WorldSaver.Restore(NewSim().Em, chunks, new SaveSection[0], warnings);
            Assert.That(warnings.Count, Is.EqualTo(1));
        }

        [Test]
        public void FileFormatsAreUpgradedStepByStep()
        {
            var file = new SaveFile { FormatVersion = SaveFile.CurrentFormatVersion - 1 };
            file.Chunks.Add(new SaveChunk("old.name", 1, new byte[] { 7 }));
            using (SaveMigrations.RegisterFile(SaveFile.CurrentFormatVersion - 1, f => f.Find("old.name").Id = "new.name"))
            {
                SaveMigrations.UpgradeFile(file);
            }

            Assert.That(file.FormatVersion, Is.EqualTo(SaveFile.CurrentFormatVersion));
            Assert.That(file.Find("new.name"), Is.Not.Null);

            var future = new SaveFile { FormatVersion = SaveFile.CurrentFormatVersion + 1 };
            Assert.Throws<InvalidDataException>(() => SaveMigrations.UpgradeFile(future));
        }

        [Test]
        public void AnEntityNoSectionOwnsIsDroppedWithAWarning()
        {
            Sim a = NewSim();
            Run(a, 4);
            Entity stray = a.Em.CreateEntity(typeof(RoadSegment));
            a.Em.SetComponentData(a.Em.CreateEntity(typeof(RoadSegment)), new RoadSegment { Start = a.Em.CreateEntity() });
            var warnings = new List<string>();
            WorldSaver.Capture(a.Em, SaveRegistry.Sections, warnings);
            Assert.That(warnings.Count, Is.EqualTo(1), "the reference to an unowned entity");
            Assert.That(a.Em.HasComponent<PersistentId>(stray), "owned entities without an id get one");
        }

        static int Count<T>(EntityManager em) where T : unmanaged, IComponentData
        {
            using EntityQuery q = em.CreateEntityQuery(typeof(T));
            return q.CalculateEntityCount();
        }
    }
}
