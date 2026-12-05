using NUnit.Framework;
using OpenSquare.Commands;
using OpenSquare.Core;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Networks;
using OpenSquare.Core.Saving;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Roads;
using OpenSquare.Simulation.Roads;
using OpenSquare.Simulation.Underground;
using OpenSquare.Simulation.Utilities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSquare.Tests
{
    /// <summary>The utility system on a real ECS world (no map loaded: the ground is flat at 0 m).</summary>
    public class UtilitySystemTests
    {
        World m_World;
        UtilitySystem m_System;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Utility Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            m_System = m_World.CreateSystemManaged<UtilitySystem>();
            UtilityRules.Current = null;
            UtilityStatus.Clear();
            TunnelPower.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            SanitationSession.Reset();   // street water is keyed by entity: leave none for the next test's world
        }

        void Apply(ISimCommand command) => command.Apply(Em, 0);

        /// <summary>A 2 by 2 block grid with power and water under every road, fed from the west.</summary>
        void Town()
        {
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            foreach (float line in new[] { -100f, 0f, 100f })
            {
                foreach (float mid in new[] { -50f, 50f })
                {
                    foreach (float3 p in new[] { new float3(mid, 0, line), new float3(line, 0, mid) })
                    {
                        Apply(new LayRoadUtilityCommand(p, UtilityKind.Power, 4));
                        Apply(new LayRoadUtilityCommand(p, UtilityKind.Water, 150));
                    }
                }
            }

            Apply(new PlaceUtilityFacilityCommand("power.transformer", new float3(-110, 0, -110), 0f, editor: true));
            Apply(new PlaceUtilityFacilityCommand("power.grid_mv", new float3(-300, 0, -100), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("power.mv_overhead", new float3(-300, 0, -100), new float3(-111.2f, 0, -110), editor: true));
            Apply(new PlaceUtilityFacilityCommand("water.bulk_connection", new float3(-300, 0, 100), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("water.pipe_300", new float3(-300, 0, 100), new float3(-100, 0, 100), editor: true));
        }

        Entity Homes(float3 at)
        {
            var place = new PlaceUtilityFacilityCommand("demand.homes", at, 0f, editor: true);
            Apply(place);
            Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null), place.Reason);
            return place.Placed;
        }

        [Test]
        public void HomesInATownWithCablesAndMainsGetPowerAndWater()
        {
            Town();
            Entity homes = Homes(new float3(-50, 0, -50));
            m_System.SolveNow();

            UtilityService s = Em.GetComponentData<UtilityService>(homes);
            Assert.That(s.Power, Is.EqualTo(PowerService.On));
            Assert.That(s.Water, Is.EqualTo(WaterService.Ok));
            Assert.That(s.WaterPressureKpa, Is.InRange(400, 500), "50 m of head on flat ground, less a little friction");
            Assert.That(UtilityStatus.Power.Served, Is.GreaterThan(0));
        }

        /// <summary>Marks the road segment through <paramref name="p"/> as a tunnel drawing <paramref name="kw"/>.</summary>
        Entity Tunnel(float3 p, float kw)
        {
            using EntityQuery q = Em.CreateEntityQuery(typeof(RoadSegment));
            using NativeArray<Entity> all = q.ToEntityArray(Allocator.Temp);
            Entity best = Entity.Null;
            float bestD = float.MaxValue;
            foreach (Entity e in all)
            {
                float d = math.distance(Em.GetComponentData<RoadSegment>(e).Curve.Position(0.5f), p);
                if (d < bestD) { bestD = d; best = e; }
            }

            Em.AddComponentData(best, new RoadTunnel { Method = Core.Underground.DigMethod.CutAndCover, LoadKw = kw, UpkeepPerYearCents = 1 });
            return best;
        }

        [Test]
        public void ATunnelDrawsItsLoadFromTheNetworkAndIsDarkWithoutIt()
        {
            Town();
            Entity near = Tunnel(new float3(-50, 0, -100), 80f);
            Apply(new BuildRoadCommand(Bezier3.Line(new float3(800, 0, 800), new float3(1000, 0, 800))));
            Entity far = Tunnel(new float3(900, 0, 800), 80f);
            m_System.SolveNow();

            Assert.That(TunnelPower.Draws(near), Is.True);
            Assert.That(TunnelPower.IsPowered(near), Is.True, "a low-voltage cable runs under it");
            Assert.That(TunnelPower.IsPowered(far), Is.False, "no line within reach: dark");
            Assert.That(TunnelPower.Dark, Is.EqualTo(1));
            Assert.That(UtilityStatus.Power.Demand, Is.GreaterThanOrEqualTo(80_000), "its 80 kW count in the demand");
        }

        /// <summary>
        /// The first town as the tutorial builds it on a new generated map
        /// (issue #637): the starting road and connections, then the player's
        /// street from the road's end with a 400 V cable and a water main under
        /// it, picked as the tools offer them first, and homes beside it.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void TheFirstTownOnANewMapGetsPowerAndWater(bool withTransformer)
        {
            var plan = Core.Setup.OutsideRoadPlan.Find(8000.0, 8000.0, (x, z) => 10.0);
            foreach (ISimCommand command in UI.MapCreation.OutsideRoadCommands(plan, Core.Setup.TrafficSide.Right))
            {
                if (!withTransformer && command is PlaceUtilityFacilityCommand f && f.Type == UI.MapCreation.StarterTransformer) continue;
                Apply(command);
                if (command is PlaceUtilityFacilityCommand placed) Assert.That(placed.Placed, Is.Not.EqualTo(Entity.Null), placed.Reason);
                if (withTransformer && command is BuildUtilityLineCommand line) Assert.That(line.Built, Is.Not.EqualTo(Entity.Null), line.Reason);
            }

            // A street square to the main road, from its town end.
            var end = new float3((float)plan.Points[0].X, 0f, (float)plan.Points[0].Z);
            float3 along = math.normalize(new float3((float)(plan.Points[1].X - plan.Points[0].X), 0f, (float)(plan.Points[1].Z - plan.Points[0].Z)));
            float3 side = new float3(-along.z, 0f, along.x);
            float3 far = end - side * 160f;
            Apply(new BuildRoadCommand(Bezier3.Line(end, far)));
            float3 middle = math.lerp(end, far, 0.5f);
            ushort cable = Presentation.Utilities.UtilityTool.ModuleSizes(UtilityKind.Power)[0], main = Presentation.Utilities.UtilityTool.ModuleSizes(UtilityKind.Water)[0];
            Apply(new LayRoadUtilityCommand(middle, UtilityKind.Power, cable));
            Apply(new LayRoadUtilityCommand(middle, UtilityKind.Water, main));
            Entity homes = Homes(middle + along * 25f);
            m_System.SolveNow();

            UtilityService s = Em.GetComponentData<UtilityService>(homes);
            Assert.That(s.Water, Is.EqualTo(WaterService.Ok));
            Assert.That(s.Power, Is.EqualTo(withTransformer ? PowerService.On : PowerService.NotConnected),
                "a street's 400 V cable is fed through the transformer, never by the 15 kV connection itself");
        }

        [Test]
        public void HomesFarFromAnyLineAreNotConnected()
        {
            Town();
            Entity far = Homes(new float3(800, 0, 800));
            m_System.SolveNow();
            UtilityService s = Em.GetComponentData<UtilityService>(far);
            Assert.That(s.Power, Is.EqualTo(PowerService.NotConnected));
            Assert.That(s.Water, Is.EqualTo(WaterService.NotConnected));
            Assert.That(s.PowerOutageSinceMs, Is.Not.EqualTo(0));
        }

        [Test]
        public void TooManyHomesTripTheCablesNearTheTransformer()
        {
            Town();

            // 32 blocks of 100 households: four in each block of the grid and a ring
            // just outside it, about 0.9 MW at noon for a 630 kVA transformer.
            float[] rows = { -75, -25, 25, 75 };
            foreach (float x in rows)
            {
                foreach (float z in rows)
                {
                    Homes(new float3(x, 0, z));
                }

                Homes(new float3(x, 0, 125));
                Homes(new float3(x, 0, -125));
                Homes(new float3(125, 0, x));
                Homes(new float3(-125, 0, x));
            }

            m_System.SolveNow();

            // The two 200 kW cables leaving the transformer are the bottleneck, so
            // they trip and darken the blocks beyond them.
            Assert.That(UtilityStatus.Tripped, Is.GreaterThan(0));
            Assert.That(UtilityStatus.Power.Ok, Is.LessThan(32));
        }

        [Test]
        public void RemovingTheFeederDarkensTheTown()
        {
            Town();
            Entity homes = Homes(new float3(-50, 0, -50));
            m_System.SolveNow();
            Assert.That(Em.GetComponentData<UtilityService>(homes).Power, Is.EqualTo(PowerService.On));

            var remove = new RemoveUtilityCommand(new float3(-200, 0, -104));
            Apply(remove);
            Assert.That(remove.Removed, Is.EqualTo("power.mv_overhead"));
            m_System.SolveNow();
            Assert.That(Em.GetComponentData<UtilityService>(homes).Power, Is.EqualTo(PowerService.NotConnected));
        }

        [Test]
        public void TheRulesetDecidesWhatThePlayerMayBuild()
        {
            var line = new BuildUtilityLineCommand("power.mv_overhead", new float3(0, 0, 0), new float3(500, 0, 0), editor: false);
            Apply(line);
            Assert.That(line.Built, Is.Not.EqualTo(Entity.Null), "the default ruleset gives the town the whole grid");

            // The Portugal ruleset: the state runs high and medium voltage.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) =>
                part == "low" || part == "distribution" ? UtilityOwner.Municipal : UtilityOwner.State);
            var refused = new BuildUtilityLineCommand("power.mv_overhead", new float3(0, 0, 200), new float3(500, 0, 200), editor: false);
            Apply(refused);
            Assert.That(refused.Built, Is.EqualTo(Entity.Null));
            Assert.That(refused.Reason, Does.Contain("national"));

            var connection = new PlaceUtilityFacilityCommand("power.grid_mv", new float3(0, 0, 400), 0f, editor: false);
            Apply(connection);
            Assert.That(connection.Placed, Is.Not.EqualTo(Entity.Null), "a connection is a request to the national operator");

            var kiosk = new PlaceUtilityFacilityCommand("power.transformer", new float3(100, 0, 400), 0f, editor: false);
            Apply(kiosk);
            Assert.That(kiosk.Placed, Is.Not.EqualTo(Entity.Null), "transformer kiosks belong to the low-voltage network");
        }

        [Test]
        public void TheStateBuildsTheNationalGridWithItsOwnPermission()
        {
            // Every shipped ruleset gives the 150 to 400 kV grid to the state (issue #249).
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "transmission" ? UtilityOwner.State : UtilityOwner.Municipal);
            var mayor = new BuildUtilityLineCommand("power.vhv_400_overhead", new float3(0, 0, 0), new float3(800, 0, 0), editor: false);
            Assert.That(CommandPermissions.For(mayor, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild));
            Apply(mayor);
            Assert.That(mayor.Built, Is.EqualTo(Entity.Null), "not the municipality's to build");
            Assert.That(mayor.Reason, Does.Contain("national"));

            GameSession.UtilitySpent = 0;
            var state = new BuildUtilityLineCommand("power.vhv_400_overhead", new float3(0, 0, 0), new float3(800, 0, 0), editor: false) { AsState = true };
            Assert.That(CommandPermissions.For(state, Em), Is.EqualTo(Core.Politics.Permissions.StateGrid), "asked of the state: state.grid");
            Apply(state);
            Assert.That(state.Built, Is.Not.EqualTo(Entity.Null));
            Assert.That(state.CostCents, Is.EqualTo(0));
            var substation = new PlaceUtilityFacilityCommand("power.substation_400", new float3(900, 0, 0), 0f, editor: false) { AsState = true };
            Assert.That(CommandPermissions.For(substation, Em), Is.EqualTo(Core.Politics.Permissions.StateGrid));
            Apply(substation);
            Assert.That(substation.Placed, Is.Not.EqualTo(Entity.Null));
            Assert.That(GameSession.UtilitySpent, Is.EqualTo(0), "the state pays for its grid");

            // A grid connection stays the player's request; municipal layers stay the municipality's even when asked of the state.
            var connection = new PlaceUtilityFacilityCommand("power.grid_400", new float3(-300, 0, 0), 0f, editor: false) { AsState = true };
            Assert.That(CommandPermissions.For(connection, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild));
            var mv = new BuildUtilityLineCommand("power.mv_overhead", new float3(0, 0, 300), new float3(400, 0, 300), editor: false) { AsState = true };
            Assert.That(CommandPermissions.For(mv, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild));
        }

        [Test]
        public void TheToolsCheckAcceptsTheStatesWorkFromAPlayerActingAsTheState()
        {
            // Issue #606: the tool sends the command only when its own check passes.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "transmission" ? UtilityOwner.State : UtilityOwner.Municipal);
            LineType line = UtilityCatalog.Line("power.vhv_400_overhead");
            FacilityType substation = UtilityCatalog.Facility("power.substation_400");
            float3 from = new float3(0, 0, 0), to = new float3(800, 0, 0), at = new float3(900, 0, 0);

            Assert.That(UtilityEditor.PreviewLine(Em, line, from, to, editor: false, asState: true), Is.Null);
            Assert.That(UtilityEditor.PreviewFacility(Em, substation, at, editor: false, asState: true), Is.Null);
            Assert.That(UtilityEditor.PreviewLine(Em, line, from, to, editor: false, asState: false), Does.Contain("national"), "a normal game");
            Assert.That(UtilityEditor.PreviewFacility(Em, substation, at, editor: false, asState: false), Does.Contain("national"));

            // Acting as the state opens only the state's work: a layer a regional body or the state keeps outside the grids stays closed.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => network == "water" ? UtilityOwner.State : UtilityOwner.Municipal);
            Assert.That(UtilityEditor.PreviewLine(Em, UtilityCatalog.Line("water.pipe_300"), from, to, editor: false, asState: true), Is.Not.Null);
        }

        [Test]
        public void TheStatesTwentyBarPipelineFeedsAGasPlant()
        {
            // Issue #607: in god mode, a 20 bar pipeline from a city gate feeds a gas plant.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "transmission" ? UtilityOwner.State : UtilityOwner.Municipal);
            var gate = new PlaceUtilityFacilityCommand("gas.city_gate", new float3(-300, 0, 0), 0f, editor: false) { AsState = true };
            Assert.That(CommandPermissions.For(gate, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild), "a city gate is a request");
            Apply(gate);
            Assert.That(gate.Placed, Is.Not.EqualTo(Entity.Null), gate.Reason);

            var mayor = new BuildUtilityLineCommand("gas.steel_300", new float3(-300, 0, 0), new float3(-100, 0, 0), editor: false);
            Apply(mayor);
            Assert.That(mayor.Built, Is.EqualTo(Entity.Null), "a normal game asks the state");

            LineType steel = UtilityCatalog.Line("gas.steel_300");
            Assert.That(UtilityEditor.PreviewLine(Em, steel, new float3(-300, 0, 0), new float3(-100, 0, 0), editor: false, asState: true), Is.Null);
            var pipeline = new BuildUtilityLineCommand("gas.steel_300", new float3(-300, 0, 0), new float3(-100, 0, 0), editor: false) { AsState = true };
            Assert.That(CommandPermissions.For(pipeline, Em), Is.EqualTo(Core.Politics.Permissions.StateGrid));
            Apply(pipeline);
            Assert.That(pipeline.Built, Is.Not.EqualTo(Entity.Null), pipeline.Reason);
            Assert.That(pipeline.CostCents, Is.EqualTo(0), "the state pays");

            var plant = new PlaceUtilityFacilityCommand("power.gas_peaker", new float3(-100, 0, 60), 0f, editor: true);
            Apply(plant);
            Assert.That(plant.Placed, Is.Not.EqualTo(Entity.Null), plant.Reason);
            m_System.SolveNow();
            Assert.That(Em.GetComponentData<PowerPlantState>(plant.Placed).FuelShort, Is.False, "gas at 20 bar from the city gate");
        }

        [Test]
        public void TheStateLaysItsCablesAndMainsUnderRoads()
        {
            // As in Portugal: 15 kV is the state's and gas distribution a private operator's (counted with the state).
            UtilityRules.Current = UtilityRules.FromOwners((network, part) =>
                (network == "power" && part == "medium") || network == "gas" ? UtilityOwner.State : UtilityOwner.Municipal);
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            float3 street = new float3(50, 0, 0);
            GameSession.UtilitySpent = 0;

            foreach ((UtilityKind kind, ushort rating) in new[] { (UtilityKind.Power, (ushort)150), (UtilityKind.Gas, (ushort)110) })
            {
                Assert.That(UtilityEditor.CheckRoadModule(Em, street, kind, rating, true, editor: false, asState: false), Does.Contain("national"));
                var mayor = new LayRoadUtilityCommand(street, kind, rating);
                Assert.That(CommandPermissions.For(mayor, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild));
                Apply(mayor);
                Assert.That(mayor.Changed, Is.False, "a normal game cannot lay it");

                Assert.That(UtilityEditor.CheckRoadModule(Em, street, kind, rating, true, editor: false, asState: true), Is.Null);
                var state = new LayRoadUtilityCommand(street, kind, rating) { AsState = true };
                Assert.That(CommandPermissions.For(state, Em), Is.EqualTo(Core.Politics.Permissions.StateGrid));
                Apply(state);
                Assert.That(state.Changed, Is.True);
                Assert.That(state.CostCents, Is.EqualTo(0));
            }

            Assert.That(GameSession.UtilitySpent, Is.EqualTo(0), "the state pays");

            // The town's own layers stay the town's even when asked of the state.
            var own = new LayRoadUtilityCommand(street, UtilityKind.Water, 150) { AsState = true };
            Assert.That(CommandPermissions.For(own, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild));
        }

        [Test]
        public void TheTownsRatingDoesNotTouchTheStatesRoadCable()
        {
            // 15 kV is the state's, 400 V the town's, as in Portugal. A road holds one power cable.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "medium" ? UtilityOwner.State : UtilityOwner.Municipal);
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            float3 street = new float3(50, 0, 0);
            var medium = new LayRoadUtilityCommand(street, UtilityKind.Power, 150) { AsState = true };
            Apply(medium);
            Assert.That(medium.Changed, Is.True);

            // Replacing it with 400 V, or taking it out by sending the 400 V rating, touches the state's cable.
            foreach (bool add in new[] { true, false })
            {
                var town = new LayRoadUtilityCommand(street, UtilityKind.Power, 4, add);
                Assert.That(UtilityEditor.CheckRoadModule(Em, street, UtilityKind.Power, 4, add, editor: false, asState: false), Does.Contain("national"));
                Apply(town);
                Assert.That(town.Changed, Is.False, add ? "replaced" : "removed");

                var asState = new LayRoadUtilityCommand(street, UtilityKind.Power, 4, add) { AsState = true };
                Assert.That(CommandPermissions.For(asState, Em), Is.EqualTo(Core.Politics.Permissions.StateGrid), "needs state.grid");
            }

            var remove = new LayRoadUtilityCommand(street, UtilityKind.Power, 4, false) { AsState = true };
            Apply(remove);
            Assert.That(remove.Changed, Is.True, "acting as the state takes it out");

            // With the state's cable gone the road is the town's again, whatever rating a removal sends.
            var own = new LayRoadUtilityCommand(street, UtilityKind.Power, 4);
            Apply(own);
            Assert.That(own.Changed, Is.True);
            var takeOut = new LayRoadUtilityCommand(street, UtilityKind.Power, 150, false);
            Assert.That(CommandPermissions.For(takeOut, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesBuild));
            Apply(takeOut);
            Assert.That(takeOut.Changed, Is.True, "the town takes out its own cable");
        }

        [Test]
        public void ATownCannotRemoveTheStatesLinesButRemovesItsOwn()
        {
            // Issue #818.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "transmission" || part == "medium" ? UtilityOwner.State : UtilityOwner.Municipal);
            Apply(new BuildUtilityLineCommand("power.vhv_400_overhead", new float3(0, 0, 0), new float3(800, 0, 0), editor: false) { AsState = true });
            float3 onLine = new float3(400, 0, 0);

            var town = new RemoveUtilityCommand(onLine);
            Assert.That(CommandPermissions.For(town, Em), Is.EqualTo(Core.Politics.Permissions.UtilitiesRemove));
            Apply(town);
            Assert.That(town.Removed, Is.Null);
            Assert.That(town.Reason, Does.Contain("national"), "the same words as building");
            Assert.That(UtilityEditor.CheckRemove(Em, onLine, 8f, editor: false, asState: false), Is.EqualTo(town.Reason), "the tool says it first");

            var state = new RemoveUtilityCommand(onLine) { AsState = true };
            Assert.That(CommandPermissions.For(state, Em), Is.EqualTo(Core.Politics.Permissions.StateGrid), "the flag alone is not trusted");
            Apply(state);
            Assert.That(state.Removed, Is.EqualTo("power.vhv_400_overhead"));

            // The town's own transformer, with the state's 15 kV line joined to it: the transformer goes, the line stays.
            var kiosk = new PlaceUtilityFacilityCommand("power.transformer", new float3(0, 0, 300), 0f, editor: true);
            Apply(kiosk);
            float3 high = Em.GetComponentData<UtilityPoint>(Em.GetComponentData<UtilityFacility>(kiosk.Placed).PointA).Position;
            var feeder = new BuildUtilityLineCommand("power.mv_overhead", high, high - new float3(300, 0, 0), editor: true);
            Apply(feeder);
            var own = new RemoveUtilityCommand(new float3(0, 0, 300), 1f);
            Apply(own);
            Assert.That(own.Removed, Is.EqualTo("power.transformer"), own.Reason);
            Assert.That(Em.Exists(feeder.Built), Is.True, "the state's line stays");
            Assert.That(Em.GetComponentData<UtilityPoint>(Em.GetComponentData<UtilityLine>(feeder.Built).A).Facility, Is.EqualTo(Entity.Null));

            Apply(new BuildUtilityLineCommand("power.lv_cable", new float3(0, 0, 600), new float3(200, 0, 600), editor: false));
            var cable = new RemoveUtilityCommand(new float3(100, 0, 600));
            Apply(cable);
            Assert.That(cable.Removed, Is.EqualTo("power.lv_cable"));
        }

        [Test]
        public void RoadWorkDoesNotTakeOutTheStatesBuriedCable()
        {
            // Issue #818: rebuilding keeps it, demolishing the road is refused.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "medium" ? UtilityOwner.State : UtilityOwner.Municipal);
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            float3 street = new float3(50, 0, 0);
            Apply(new LayRoadUtilityCommand(street, UtilityKind.Power, 150) { AsState = true });
            Entity Segment() => RoadNetworkEditor.FindSegment(Em, street, 4f, out _);
            bool HasCable()
            {
                foreach (UndergroundModule m in Core.Roads.SegmentCrossSection.Read(Em, Segment()).Modules)
                {
                    if (m.Kind == UtilityKind.Power && m.Rating == 150) return true;
                }

                return false;
            }

            Assert.That(HasCable(), Is.True);
            Core.Roads.Lanes.CrossSection bare = Core.Roads.SegmentCrossSection.Read(Em, Segment()).Clone();
            bare.Modules.Clear();

            var rebuild = new SetCrossSectionCommand(street, bare);
            Apply(rebuild);
            Assert.That(HasCable(), Is.True, "the rest of the change goes through; the state's cable stays");

            var bulldoze = new BulldozeRoadCommand(street);
            Apply(bulldoze);
            Assert.That(bulldoze.Removed, Is.False);
            Assert.That(bulldoze.Reason, Does.Contain("national"));
            Assert.That(Segment(), Is.Not.EqualTo(Entity.Null));

            // Done as the state, each asks for state.grid besides the road's permission.
            Assert.That(CommandPermissions.AllFor(new SetCrossSectionCommand(street, bare) { AsState = true }, Em), Has.Member(Core.Politics.Permissions.StateGrid));
            var asState = new BulldozeRoadCommand(street) { AsState = true };
            Assert.That(CommandPermissions.AllFor(asState, Em), Has.Member(Core.Politics.Permissions.StateGrid));
            Apply(new SetCrossSectionCommand(street, bare) { AsState = true });
            Assert.That(HasCable(), Is.False);

            // With nothing of the state's under it the road is the town's to demolish, and state.grid is not asked.
            Assert.That(CommandPermissions.AllFor(new BulldozeRoadCommand(street) { AsState = true }, Em), Has.No.Member(Core.Politics.Permissions.StateGrid));
            var after = new BulldozeRoadCommand(street);
            Apply(after);
            Assert.That(after.Removed, Is.True, after.Reason);
        }

        [Test]
        public void ATownCannotTakeTheStatesCableWithARoundabout()
        {
            // #818, tested in #828: a road wholly inside the ring goes, and with it the state's cable; the ring carries the rest.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "medium" ? UtilityOwner.State : UtilityOwner.Municipal);
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Core.Roads.Bezier3.Line(new float3(-200, 0, 0), new float3(200, 0, 0))), Is.GreaterThan(0));
            Assert.That(RoadNetworkEditor.BuildRoad(Em, Core.Roads.Bezier3.Line(float3.zero, new float3(0, 0, 15))), Is.GreaterThan(0));
            float3 stub = new float3(0, 0, 8);
            var cable = new LayRoadUtilityCommand(stub, UtilityKind.Power, 150) { AsState = true };
            Apply(cable);
            Assert.That(cable.Changed, Is.True);

            var town = new BuildRoundaboutCommand(float3.zero, Core.Roads.Lanes.RoundaboutSize.TwoLane, Core.Terrain.TerraformContext.Game);
            Apply(town);
            Assert.That(town.Built, Is.False);
            Assert.That(town.Reason, Does.Contain("national"));
            Assert.That(RoadNetworkEditor.FindSegment(Em, stub, 2f, out _), Is.Not.EqualTo(Entity.Null), "nothing changed");

            var panel = new SetJunctionRoundaboutCommand(new float3(1, 0, 1), Core.Roads.Lanes.RoundaboutSize.TwoLane, Core.Terrain.TerraformContext.Game);
            Apply(panel);
            Assert.That(panel.Built, Is.False);
            Assert.That(panel.Reason, Is.EqualTo(town.Reason), "the junction panel says the same");

            Assert.That(CommandPermissions.AllFor(new BuildRoundaboutCommand(float3.zero, Core.Roads.Lanes.RoundaboutSize.TwoLane, Core.Terrain.TerraformContext.Game) { AsState = true }, Em),
                Has.Member(Core.Politics.Permissions.StateGrid));
            Assert.That(CommandPermissions.AllFor(new SetJunctionRoundaboutCommand(new float3(1, 0, 1), Core.Roads.Lanes.RoundaboutSize.TwoLane, Core.Terrain.TerraformContext.Game) { AsState = true }, Em),
                Has.Member(Core.Politics.Permissions.StateGrid));
            Assert.That(CommandPermissions.AllFor(new BuildRoundaboutCommand(float3.zero, Core.Roads.Lanes.RoundaboutSize.TwoLane, Core.Terrain.TerraformContext.Game), Em),
                Has.No.Member(Core.Politics.Permissions.StateGrid), "not asked of the town");

            var editor = new BuildRoundaboutCommand(float3.zero, Core.Roads.Lanes.RoundaboutSize.TwoLane, Core.Terrain.TerraformContext.ScenarioEditor);
            Apply(editor);
            Assert.That(editor.Built, Is.True, editor.Reason);
        }

        [Test]
        public void AreaBulldozeNamesTheRoadWithTheStatesCableAndOnlyIt()
        {
            // #818, tested in #828. With no government the player may act as the state, so the item asks for state.grid.
            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "medium" ? UtilityOwner.State : UtilityOwner.Municipal);
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            float3 street = new float3(50, 0, 0);
            Apply(new LayRoadUtilityCommand(street, UtilityKind.Power, 150) { AsState = true });
            Entity carrying = RoadNetworkEditor.FindSegment(Em, street, 4f, out _);

            AreaBulldoze.Found found = AreaBulldoze.Find(Em, Core.Roads.AreaSelection.Drag(-150f, -150f, 150f, 150f));
            int asking = 0;
            foreach (AreaBulldoze.Item item in found.Select(Core.Roads.DemolitionFilter.Roads, out _))
            {
                var road = (BulldozeRoadCommand)item.Command;
                bool cable = RoadNetworkEditor.FindSegment(Em, road.Point, road.Radius, out _) == carrying;
                Assert.That(System.Linq.Enumerable.Contains(CommandPermissions.AllFor(road, Em), Core.Politics.Permissions.StateGrid), Is.EqualTo(cable));
                if (!cable) continue;
                asking++;

                // The same road taken by the town: refused, and the tool leaves it out first.
                var town = new BulldozeRoadCommand(road.Point, road.Radius);
                Assert.That(AreaBulldoze.StateRefusal(Em, town), Does.Contain("national"));
                Apply(town);
                Assert.That(town.Removed, Is.False);
            }

            Assert.That(asking, Is.EqualTo(1));
            Assert.That(Em.Exists(carrying), Is.True);
        }

        [Test]
        public void RemovalsThatFindNothingSayWhy()
        {
            // #632's leftovers, done in #828.
            var utility = new RemoveUtilityCommand(new float3(900, 0, 900));
            Apply(utility);
            Assert.That(utility.Removed, Is.Null);
            Assert.That(utility.Reason, Is.Not.Null.And.Not.Empty);

            var mall = new RemoveUndergroundMallCommand(new float3(900, 0, 900));
            Apply(mall);
            Assert.That(mall.Removed, Is.Null);
            Assert.That(mall.Reason, Is.Not.Null.And.Not.Empty);

            var section = new SetCrossSectionCommand(new float3(900, 0, 900), Core.Roads.Lanes.RoadPresets.Get(Core.Roads.Lanes.RoadPresets.LocalStreet));
            Apply(section);
            Assert.That(section.Applied, Is.False);
            Assert.That(section.Reason, Is.Not.Null.And.Not.Empty);
        }

        [Test]
        public void ConcessionsPayForTheLayersTheyRun()
        {
            GameSession.UtilitySpent = 0;
            GameSession.ConcessionSpent = 0;
            Apply(new BuildUtilityLineCommand("power.lv_cable", new float3(0, 0, 0), new float3(100, 0, 0), editor: false));
            Assert.That(GameSession.UtilitySpent, Is.GreaterThan(0), "run directly: the city pays");

            var hand = new SetUtilityOperatorCommand(UtilityLayer.PowerLowVoltage, UtilityOperator.Concession);
            Apply(hand);
            Assert.That(hand.Reason, Is.Null);
            double spent = GameSession.UtilitySpent;
            Apply(new BuildUtilityLineCommand("power.lv_cable", new float3(0, 0, 50), new float3(100, 0, 50), editor: false));
            Assert.That(GameSession.UtilitySpent, Is.EqualTo(spent), "under a concession the operator pays");
            Assert.That(GameSession.ConcessionSpent, Is.GreaterThan(0));

            UtilityRules.Current = UtilityRules.FromOwners((network, part) => part == "transmission" ? UtilityOwner.State : UtilityOwner.Municipal);
            var refused = new SetUtilityOperatorCommand(UtilityLayer.PowerTransmission, UtilityOperator.Concession);
            Apply(refused);
            Assert.That(refused.Reason, Is.Not.Null);
        }

        [Test]
        public void AConcessionRunsUnderAContractThatIsSettledMonthly()
        {
            Town();
            Homes(new float3(-50, 0, -50));
            m_System.SolveNow();
            Apply(new SetUtilityOperatorCommand(UtilityLayer.PowerLowVoltage, UtilityOperator.Concession, editor: false));
            Assert.That(ConcessionContracts.TryGet(Em, UtilityLayer.PowerLowVoltage, out ConcessionContract c), Is.True, "handing a layer over signs a contract");
            Assert.That(c.SignedMonth, Is.EqualTo(GameCalendar.MonthNumber(GameCalendar.ToMilliseconds(2027, 4, 14))));

            long may = GameCalendar.ToMilliseconds(2027, 5, 1, 1);
            UtilityConcessionSystem.Step(Em, may);
            ConcessionContracts.TryGet(Em, UtilityLayer.PowerLowVoltage, out c);
            Assert.That(c.NextMonth, Is.EqualTo(GameCalendar.MonthNumber(may)), "April was settled");
            Assert.That(c.LastBillingCents, Is.GreaterThan(0), "the homes were billed for their electricity");
            Assert.That(c.RentPaidCents, Is.GreaterThan(0));
            Assert.That(c.BreachMonths, Is.Zero, "the homes have power");

            Apply(new SetUtilityOperatorCommand(UtilityLayer.PowerLowVoltage, UtilityOperator.Direct, editor: false));
            Assert.That(ConcessionContracts.TryGet(Em, UtilityLayer.PowerLowVoltage, out _), Is.False, "taking it back ends the contract");

            // A layer under concession without a contract (an older save) gets one at the next step.
            UtilityEditor.SetOperator(Em, UtilityLayer.WaterDistribution, UtilityOperator.Concession);
            UtilityConcessionSystem.Step(Em, may);
            Assert.That(ConcessionContracts.TryGet(Em, UtilityLayer.WaterDistribution, out _), Is.True);
        }

        [Test]
        public void ALineJoinsAnExistingPointOfTheSameVoltageOnly()
        {
            Apply(new BuildUtilityLineCommand("power.mv_overhead", new float3(0, 0, 0), new float3(200, 0, 0), editor: true));
            Apply(new BuildUtilityLineCommand("power.mv_overhead", new float3(205, 0, 3), new float3(200, 0, 200), editor: true));
            using EntityQuery points = Em.CreateEntityQuery(typeof(UtilityPoint));
            Assert.That(points.CalculateEntityCount(), Is.EqualTo(3), "the second line starts from the first one's end");

            Apply(new BuildUtilityLineCommand("power.lv_overhead", new float3(203, 0, 2), new float3(300, 0, 0), editor: true));
            Assert.That(points.CalculateEntityCount(), Is.EqualTo(5), "a 400 V line does not join a 15 kV pole");
        }

        [Test]
        public void ReservoirsDrainAndRefill()
        {
            // A tower on its own: no source, so it gives water until it is empty.
            var tower = new PlaceUtilityFacilityCommand("water.tower", new float3(0, 0, 0), 0f, editor: true);
            Apply(tower);
            Apply(new BuildUtilityLineCommand("water.pipe_150", new float3(0, 0, 0), new float3(0, 0, 300), editor: true));
            Entity homes = Homes(new float3(30, 0, 200));
            long before = Em.GetComponentData<UtilityFacility>(tower.Placed).StoredLitres;
            m_System.SolveNow();
            m_System.SolveNow();
            Assert.That(Em.GetComponentData<UtilityService>(homes).Water, Is.EqualTo(WaterService.Ok));
            Assert.That(Em.GetComponentData<UtilityFacility>(tower.Placed).StoredLitres, Is.LessThan(before));
        }

        /// <summary>
        /// A water main ended in the middle of a street, far from its junctions,
        /// joins the main under the street there (#877): homes along the street are
        /// fed through it, and the tool's preview says the end joins. Before, only an
        /// end within 20 m of a junction joined, and this one fed nothing.
        /// </summary>
        [TestCase(true)]
        [TestCase(false)]
        public void AMainEndedMidStreetFeedsTheHomesAlongIt(bool mainUnderTheStreet)
        {
            Apply(new BuildRoadCommand(Bezier3.Line(new float3(0, 0, 0), new float3(400, 0, 0))));
            if (mainUnderTheStreet) Apply(new LayRoadUtilityCommand(new float3(200, 0, 0), UtilityKind.Water, 150));
            Apply(new PlaceUtilityFacilityCommand("water.bulk_connection", new float3(170, 0, -200), 0f, editor: true));
            LineType pipe = UtilityCatalog.Line("water.pipe_300");
            float3 end = new float3(170, 0, 2);   // on the carriageway, 170 m and 230 m from the street's junctions

            Assert.That(UtilityEditor.LineEndJoins(Em, pipe, end, out bool onStreet), Is.EqualTo(mainUnderTheStreet), "the preview's colour");
            Assert.That(onStreet, Is.True);
            Assert.That(UtilityEditor.LineEndJoins(Em, pipe, new float3(170, 0, -60), out bool offStreet), Is.False, "open ground joins nothing");
            Assert.That(offStreet, Is.False);

            var line = new BuildUtilityLineCommand("water.pipe_300", new float3(170, 0, -200), end, editor: true);
            Apply(line);
            Assert.That(line.Built, Is.Not.EqualTo(Entity.Null), line.Reason);
            Entity joint = Em.GetComponentData<UtilityLine>(line.Built).B;
            Assert.That(Em.GetComponentData<UtilityPoint>(joint).RoadNode, Is.EqualTo(Entity.Null), "no junction within reach of the end");

            Entity homes = Homes(new float3(330, 0, 30));   // along the street's far half, beyond where the main ends
            m_System.SolveNow();
            Assert.That(Em.GetComponentData<UtilityService>(homes).Water, mainUnderTheStreet ? Is.EqualTo(WaterService.Ok) : Is.Not.EqualTo(WaterService.Ok));
        }

        [Test]
        public void ModuleDefaultsPutTheSewerDeepest()
        {
            UndergroundModule sewer = UndergroundModule.Standard(UtilityKind.Sewage, 300);
            UndergroundModule water = UndergroundModule.Standard(UtilityKind.Water, 150);
            Assert.That(sewer.Depth, Is.GreaterThan(water.Depth));
            Assert.That(UndergroundModule.Standard(UtilityKind.Power, 4).Offset, Is.Not.EqualTo(water.Offset));
        }

        [Test]
        public void ANetworkSurvivesSaveAndLoad()
        {
            Town();
            Entity homes = Homes(new float3(-50, 0, -50));
            Apply(new SetUtilityOperatorCommand(UtilityLayer.PowerLowVoltage, UtilityOperator.Concession));
            // Only the roads and the utilities: no map is loaded in these tests.
            var sections = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(SaveRegistry.Sections,
                x => x.Id == "core.roads" || x.Id == "utilities.networks"));
            Assert.That(sections.Count, Is.EqualTo(2));
            ulong saved = WorldSaver.StateHash(Em, sections);
            var warnings = new System.Collections.Generic.List<string>();
            var chunks = WorldSaver.Capture(Em, sections, warnings);
            Assert.That(warnings, Is.Empty);

            using var other = new World("Loaded Utility World");
            Entity clock = other.EntityManager.CreateEntity(typeof(SimClock));
            other.EntityManager.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 4, 14, 12)));
            WorldSaver.Restore(other.EntityManager, chunks, sections, warnings);
            Assert.That(WorldSaver.StateHash(other.EntityManager, sections), Is.EqualTo(saved));
            Assert.That(UtilityEditor.OperatorOf(other.EntityManager, UtilityLayer.PowerLowVoltage), Is.EqualTo(UtilityOperator.Concession));

            UtilitySystem loaded = other.CreateSystemManaged<UtilitySystem>();
            loaded.SolveNow();
            using EntityQuery consumers = other.EntityManager.CreateEntityQuery(typeof(UtilityService));
            using NativeArray<UtilityService> services = consumers.ToComponentDataArray<UtilityService>(Allocator.Temp);
            Assert.That(services.Length, Is.EqualTo(1));
            Assert.That(services[0].Power, Is.EqualTo(PowerService.On), "the loaded town still has power");
            Assert.That(services[0].Water, Is.EqualTo(WaterService.Ok));
        }
    }
}
