using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Sewers, storm drains and wells in the utility system, on a real ECS world (no map: the ground is flat at 0 m).</summary>
    public class DrainageSystemTests
    {
        sealed class FlatGround : IGroundwaterGeology
        {
            public long GroundMm(float x, float z) => 0;
            public long NaturalTableMm(float x, float z) => -5_000;
            public long BoreholeYieldMlPerS(float x, float z, int depthM) => 15_000;
            public int RechargePermille(float x, float z) => 250;
        }

        World m_World;
        UtilitySystem m_System;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Drainage Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 7, 14, 12)));   // a dry July noon
            m_System = m_World.CreateSystemManaged<UtilitySystem>();
            UtilityRules.Current = null;
            UtilityStatus.Clear();
            GroundwaterSession.Override(new FlatGround());
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            GroundwaterSession.Override(null);
            GroundwaterSession.Reset();
            SanitationSession.Reset();   // street water is keyed by entity: leave none for the next test's world
            FloodDamageSession.Reset();
        }

        void Apply(ISimCommand command) => command.Apply(Em, 0);

        /// <summary>A 2 by 2 block grid with power and water under every road, fed from the west; with sewers too if asked.</summary>
        void Town(bool sewers, bool interceptor)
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
                        if (sewers)
                        {
                            var sewer = new LayRoadUtilityCommand(p, UtilityKind.Sewage, 300);
                            Apply(sewer);
                            Assert.That(sewer.Changed, Is.True);
                        }
                    }
                }
            }

            Apply(new PlaceUtilityFacilityCommand("power.transformer", new float3(-110, 0, -110), 0f, editor: true));
            Apply(new PlaceUtilityFacilityCommand("power.grid_mv", new float3(-300, 0, -100), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("power.mv_overhead", new float3(-300, 0, -100), new float3(-111.2f, 0, -110), editor: true));
            Apply(new PlaceUtilityFacilityCommand("water.bulk_connection", new float3(-300, 0, 100), 0f, editor: true));
            Apply(new BuildUtilityLineCommand("water.pipe_300", new float3(-300, 0, 100), new float3(-100, 0, 100), editor: true));

            if (interceptor)
            {
                var connection = new PlaceUtilityFacilityCommand("sewage.connection", new float3(250, 0, -100), 0f, editor: true);
                Apply(connection);
                Assert.That(connection.Placed, Is.Not.EqualTo(Entity.Null), connection.Reason);
                var main = new BuildUtilityLineCommand("sewage.pipe_400", new float3(100, 0, -100), new float3(250, 0, -100), editor: true);
                Apply(main);
                Assert.That(main.Built, Is.Not.EqualTo(Entity.Null), main.Reason);
            }
        }

        Entity Homes(float3 at)
        {
            var place = new PlaceUtilityFacilityCommand("demand.homes", at, 0f, editor: true);
            Apply(place);
            Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null), place.Reason);
            return place.Placed;
        }

        [Test]
        public void SeweredHomesSendTheirSewageToTheInterceptor()
        {
            Town(sewers: true, interceptor: true);
            Entity homes = Homes(new float3(-50, 0, -50));
            m_System.SolveNow();

            UtilityService s = Em.GetComponentData<UtilityService>(homes);
            Assert.That(s.Water, Is.EqualTo(WaterService.Ok));
            Assert.That(s.Sewage, Is.EqualTo(DrainService.Ok));
            Assert.That(s.SewageOutageSinceMs, Is.Zero);
            Assert.That(UtilityStatus.SewageTreated, Is.GreaterThan(0));
            Assert.That(UtilityStatus.SewageTreated, Is.EqualTo(UtilityStatus.Sewage.Served));
            Assert.That(UtilityStatus.SewageLeaking, Is.Zero);
            Assert.That(UtilityStatus.Modules.Keys, Has.Some.Matches<(Entity, UtilityKind, ushort)>(k => k.Item2 == UtilityKind.Sewage));
        }

        [Test]
        public void SewersWithNoOutletLeaveSewageWithNowhereToGo()
        {
            Town(sewers: true, interceptor: false);
            Entity homes = Homes(new float3(-50, 0, -50));
            m_System.SolveNow();

            UtilityService s = Em.GetComponentData<UtilityService>(homes);
            Assert.That(s.Sewage, Is.EqualTo(DrainService.NoOutlet));
            Assert.That(s.SewageOutageSinceMs, Is.Not.Zero);
            Assert.That(UtilityStatus.SewageNoOutlet, Is.EqualTo(1));
            Assert.That(UtilityStatus.SewageLeaking, Is.GreaterThan(0), "it soaks into the ground");
        }

        [Test]
        public void HomesWithoutSewersUseACesspitThatPollutesTheGround()
        {
            Town(sewers: false, interceptor: false);
            Entity homes = Homes(new float3(-50, 0, -50));
            m_System.SolveNow();
            for (int i = 0; i < 6; i++)
            {
                AdvanceAndSolve(10 * GameCalendar.MsPerMinute);
            }

            Assert.That(Em.GetComponentData<UtilityService>(homes).Sewage, Is.EqualTo(DrainService.NotConnected));
            GroundwaterField field = GroundwaterSession.Field;
            Assert.That(field.PollutionPpb(field.CellOf(-50, -50)), Is.GreaterThan(0));
        }

        [Test]
        public void AWellOnPollutedGroundIsClosed()
        {
            Town(sewers: false, interceptor: false);
            var well = new PlaceUtilityFacilityCommand("water.well", new float3(-130, 0, 0), 0f, editor: true);
            Apply(well);
            Assert.That(well.Placed, Is.Not.EqualTo(Entity.Null), well.Reason);
            Apply(new BuildUtilityLineCommand("water.pipe_150", new float3(-130, 0, 0), new float3(-100, 0, 0), editor: true));
            m_System.SolveNow();

            FacilityStatus clean = UtilityStatus.Facilities[well.Placed];
            Assert.That(clean.IsWell, Is.True);
            Assert.That(clean.Well, Is.EqualTo(WellState.Ok));
            Assert.That(clean.Available, Is.EqualTo(15_000));

            // A big spill right by the well: 2 % wastewater in the ground there.
            GroundwaterField field = GroundwaterSession.Field;
            long litres = field.CellWaterLitres / 50;
            field.Step(1000, 0, null, new[] { new GroundwaterFlux(-130, 0, litres) }, null);
            Assert.That(field.PollutionPpb(field.CellOf(-130, 0)), Is.GreaterThan(GroundwaterField.PollutionClosePpb));

            m_System.SolveNow();
            FacilityStatus closed = UtilityStatus.Facilities[well.Placed];
            Assert.That(closed.Well, Is.EqualTo(WellState.Closed));
            Assert.That(closed.Available, Is.Zero);
            Assert.That(UtilityStatus.WellsClosed, Is.EqualTo(1));
        }

        [Test]
        public void StormDrainsAndTreatmentWorksAreUtilityFacilities()
        {
            Assert.That(UtilityEditor.FeatureOf(UtilityKind.Storm), Is.EqualTo(Core.Rules.Features.Sewage));
            var basin = new PlaceUtilityFacilityCommand("storm.basin", new float3(400, 0, 400), 0f, editor: true);
            Apply(basin);
            Assert.That(basin.Placed, Is.Not.EqualTo(Entity.Null), basin.Reason);
            Assert.That(Em.GetComponentData<UtilityFacility>(basin.Placed).StoredLitres, Is.Zero, "basins start empty");

            var drain = new BuildUtilityLineCommand("storm.pipe_600", new float3(400, 0, 400), new float3(400, 0, 600), editor: true);
            Apply(drain);
            Assert.That(drain.Built, Is.Not.EqualTo(Entity.Null), drain.Reason);
            m_System.SolveNow();
            Assert.That(UtilityStatus.Lines.ContainsKey(drain.Built), Is.True);
            Assert.That(UtilityStatus.Lines[drain.Built].NoFall, Is.False, "200 m of level ground is within the deepening allowance");
        }

        [Test]
        public void TheGroundwaterSurvivesSaveAndLoad()
        {
            GroundwaterField field = GroundwaterSession.Field;
            field.Step(600, 0, new[] { new GroundwaterFlux(0, 0, 200_000) }, new[] { new GroundwaterFlux(1000, 1000, 5_000) }, null);
            long table = field.TableMm(field.CellOf(0, 0));
            long pollution = field.PollutionPpb(field.CellOf(1000, 1000));

            var sections = new List<SaveSection>();
            foreach (SaveSection x in SaveRegistry.Sections)
            {
                if (x.Id == "utilities.groundwater")
                {
                    sections.Add(x);
                }
            }

            Assert.That(sections.Count, Is.EqualTo(1));
            var warnings = new List<string>();
            var chunks = WorldSaver.Capture(Em, sections, warnings);
            GroundwaterSession.Reset();
            Assert.That(GroundwaterSession.Field.TableMm(GroundwaterSession.Field.CellOf(0, 0)), Is.Not.EqualTo(table));

            using var other = new World("Loaded Groundwater World");
            WorldSaver.Restore(other.EntityManager, chunks, sections, warnings);
            Assert.That(warnings, Is.Empty);
            GroundwaterField loaded = GroundwaterSession.Field;
            Assert.That(loaded.TableMm(loaded.CellOf(0, 0)), Is.EqualTo(table));
            Assert.That(loaded.PollutionPpb(loaded.CellOf(1000, 1000)), Is.EqualTo(pollution));
        }

        [Test]
        public void ABasinLetsItsWaterOutDownTheDrainsOrElseOnlySeepsAway()
        {
            var basin = new PlaceUtilityFacilityCommand("storm.basin", new float3(400, 0, 400), 0f, editor: true);
            Apply(basin);
            Assert.That(basin.Placed, Is.Not.EqualTo(Entity.Null), basin.Reason);
            UtilityFacility data = Em.GetComponentData<UtilityFacility>(basin.Placed);
            data.StoredLitres = 1_000_000;
            Em.SetComponentData(basin.Placed, data);

            // Nothing downstream: it only seeps through its floor.
            m_System.SolveNow();
            FacilityStatus alone = UtilityStatus.Facilities[basin.Placed];
            Assert.That(alone.ReleasedTo, Is.EqualTo(BasinOutlet.Ground));
            Assert.That(alone.Released, Is.EqualTo(UtilitySystem.BasinSeepMlPerS));
            long afterSeeping = Em.GetComponentData<UtilityFacility>(basin.Placed).StoredLitres;
            Assert.That(afterSeeping, Is.LessThan(1_000_000));

            // A drain to an outfall: it empties through its throttle.
            var outfall = new PlaceUtilityFacilityCommand("storm.outfall", new float3(400, 0, 600), 0f, editor: true);
            Apply(outfall);
            Assume.That(outfall.Placed, Is.Not.EqualTo(Entity.Null), outfall.Reason);
            Apply(new BuildUtilityLineCommand("storm.pipe_600", new float3(400, 0, 400), new float3(400, 0, 600), editor: true));
            AdvanceAndSolve(UtilitySystem.SolveIntervalMs);
            FacilityStatus drained = UtilityStatus.Facilities[basin.Placed];
            Assert.That(drained.ReleasedTo, Is.EqualTo(BasinOutlet.Drains));
            Assert.That(drained.Released, Is.EqualTo(UtilityCatalog.Facility("storm.basin").DrainMlPerS));
            Assert.That(UtilityStatus.Facilities[outfall.Placed].Output, Is.EqualTo(drained.Released), "it reaches the outfall");
            Assert.That(Em.GetComponentData<UtilityFacility>(basin.Placed).StoredLitres, Is.LessThan(afterSeeping - 60_000));
        }

        void AdvanceAndSolve(long ms)
        {
            EntityQuery q = Em.CreateEntityQuery(typeof(SimClock));
            SimClock clock = q.GetSingleton<SimClock>();
            clock.CalendarMs += ms;
            q.SetSingleton(clock);
            q.Dispose();
            m_System.SolveNow();
        }
    }
}
