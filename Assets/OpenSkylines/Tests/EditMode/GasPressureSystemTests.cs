using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;
using OpenSkylines.Simulation.Underground;
using OpenSkylines.Simulation.Utilities;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Gas pressure tiers in the utility solve (issue #254), on a real ECS world with no map (flat ground at 0 m).</summary>
    public class GasPressureSystemTests
    {
        World m_World;
        UtilitySystem m_System;
        EntityManager Em => m_World.EntityManager;

        static readonly float3 Gate = new float3(-300, 0, 0);

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Gas Pressure Test World");
            Entity clock = Em.CreateEntity(typeof(SimClock));
            Em.SetComponentData(clock, SimClock.Create(7, GameCalendar.ToMilliseconds(2027, 1, 12, 10)));
            m_System = m_World.CreateSystemManaged<UtilitySystem>();
            m_System.TestWeather = new WeatherSample(50, 600);
            UtilityRules.Current = null;
            UtilityStatus.Clear();
            TunnelPower.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            m_World.Dispose();
            SanitationSession.Reset();
        }

        void Apply(ISimCommand command) => command.Apply(Em, 0);

        Entity Place(string type, float3 at)
        {
            var place = new PlaceUtilityFacilityCommand(type, at, 0f, editor: true);
            Apply(place);
            Assert.That(place.Placed, Is.Not.EqualTo(Entity.Null), place.Reason);
            return place.Placed;
        }

        /// <summary>A city gate, its pipeline east to x = <paramref name="pipelineEnd"/>, and a 200 mm main from x = <paramref name="mainStart"/> to 200 m.</summary>
        void Network(float pipelineEnd, float mainStart)
        {
            Place("gas.city_gate", Gate);
            Apply(new BuildUtilityLineCommand("gas.steel_300", Gate, new float3(pipelineEnd, 0, 0), editor: true));
            Apply(new BuildUtilityLineCommand("gas.pipe_200", new float3(mainStart, 0, 0), new float3(200, 0, 0), editor: true));
        }

        PowerService GasOf(Entity building) => Em.GetComponentData<UtilityService>(building).Gas;

        [Test]
        public void AJointBetweenThePipelineAndAMainCarriesNoGas()
        {
            Network(0f, 0f);
            Entity homes = Place("demand.homes", new float3(100, 0, 30));
            m_System.SolveNow();
            Assert.That(GasOf(homes), Is.Not.EqualTo(PowerService.On), "20 bar does not go into a 4 bar main without a regulator");
        }

        [Test]
        public void ARegulatingStationFeedsTheMainsFromThePipeline()
        {
            // The station first, then the pipeline to its one end and the main from its other (2.4 m either side).
            Place(GasPressure.RegulatorTypeId, float3.zero);
            Network(-2.4f, 2.4f);
            Entity homes = Place("demand.homes", new float3(100, 0, 30));
            m_System.SolveNow();
            Assert.That(GasOf(homes), Is.EqualTo(PowerService.On));
            Assert.That(UtilityStatus.Gas.Served, Is.GreaterThan(0));
        }

        [Test]
        public void MainsLaidFromTheCityGateNeedNoRegulator()
        {
            Place("gas.city_gate", Gate);
            Apply(new BuildUtilityLineCommand("gas.pipe_200", Gate, new float3(0, 0, 0), editor: true));
            Entity homes = Place("demand.homes", new float3(-150, 0, 30));
            m_System.SolveNow();
            Assert.That(GasOf(homes), Is.EqualTo(PowerService.On), "the gate regulates at its own site");
        }

        [Test]
        public void IndustryTapsThePipelineAndHomesDoNot()
        {
            Network(0f, 0f);
            Entity works = Place("demand.industry", new float3(-150, 0, 40));
            Entity homes = Place("demand.homes", new float3(-200, 0, 30));
            m_System.SolveNow();
            Assert.That(GasOf(works), Is.EqualTo(PowerService.On), "a factory by the pipeline has its own metering station");
            Assert.That(GasOf(homes), Is.EqualTo(PowerService.NotConnected), "homes need a main");
        }

        [Test]
        public void AGasPlantBurnsPipelineGasAndAMainCannotFeedIt()
        {
            // From the gate: the pipeline east, and a main north that has gas too (the gate regulates at its site).
            Place("gas.city_gate", Gate);
            Apply(new BuildUtilityLineCommand("gas.steel_300", Gate, new float3(-100, 0, 0), editor: true));
            Apply(new BuildUtilityLineCommand("gas.pipe_200", Gate, new float3(-300, 0, 400), editor: true));
            Entity homes = Place("demand.homes", new float3(-260, 0, 300));
            Entity onPipeline = Place("power.gas_peaker", new float3(-180, 0, 60));
            Entity onMain = Place("power.gas_peaker", new float3(-360, 0, 300));
            m_System.SolveNow();
            Assert.That(GasOf(homes), Is.EqualTo(PowerService.On), "the main has gas");
            Assert.That(Em.GetComponentData<PowerPlantState>(onPipeline).FuelShort, Is.False, "gas at 20 bar");
            Assert.That(Em.GetComponentData<PowerPlantState>(onMain).FuelShort, Is.True, "a 4 bar main cannot feed its turbines");
        }

        [Test]
        public void AnOlderSaveGetsAStationWhereThePipelineMetAMain()
        {
            Network(0f, 0f);
            Entity homes = Place("demand.homes", new float3(100, 0, 30));
            Assert.That(UtilitySaveSection.PlaceRegulatorsWherePressuresMeet(Em), Is.EqualTo(1));
            Assert.That(UtilitySaveSection.PlaceRegulatorsWherePressuresMeet(Em), Is.Zero, "once");
            m_System.SolveNow();
            Assert.That(GasOf(homes), Is.EqualTo(PowerService.On), "the joint carries gas as it did before the tiers");

            // Taking the station out again leaves the joint and both lines.
            using EntityQuery lines = Em.CreateEntityQuery(typeof(UtilityLine));
            int before = lines.CalculateEntityCount();
            Assert.That(UtilityEditor.Remove(Em, float3.zero, 1f), Is.EqualTo(GasPressure.RegulatorTypeId));
            Assert.That(lines.CalculateEntityCount(), Is.EqualTo(before));
            m_System.SolveNow();
            Assert.That(GasOf(homes), Is.Not.EqualTo(PowerService.On));
        }
    }
}
