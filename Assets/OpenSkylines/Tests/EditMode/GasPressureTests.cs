using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Utilities;

namespace OpenSkylines.Tests
{
    /// <summary>Gas at the pipeline's and the mains' pressures, regulators between them, and what industry and power plants take (issue #254).</summary>
    public class GasPressureTests
    {
        [Test]
        public void ThePipelineRunsAtTransmissionPressureAndTheMainsAtDistribution()
        {
            Assert.That(GasPressure.TierOf(UtilityCatalog.Line("gas.steel_300")), Is.EqualTo(GasPressureTier.Transmission));
            foreach (string id in new[] { "gas.pipe_63", "gas.pipe_110", "gas.pipe_200" })
            {
                Assert.That(GasPressure.TierOf(UtilityCatalog.Line(id)), Is.EqualTo(GasPressureTier.Distribution), id);
            }

            Assert.That(GasPressure.TierOf(UtilityCatalog.ForModule(UtilityKind.Gas, 110)), Is.EqualTo(GasPressureTier.Distribution), "the mains under roads");
            Assert.That(GasPressure.Bar(GasPressureTier.Transmission), Is.GreaterThan(GasPressure.Bar(GasPressureTier.Distribution)));
            Assert.That(GasPressure.NodeKey(GasPressureTier.Transmission), Is.Not.EqualTo(GasPressure.NodeKey(GasPressureTier.Distribution)));
            Assert.That(GasPressure.NodeKey(GasPressureTier.Distribution), Is.Not.EqualTo((ushort)0), "a point keyed without its tier joins nothing");
        }

        [Test]
        public void ARegulatingStationIsAGasFacilityOnTheMainsLayer()
        {
            FacilityType regulator = UtilityCatalog.Facility(GasPressure.RegulatorTypeId);
            Assert.That(regulator, Is.Not.Null);
            Assert.That(GasPressure.IsRegulator(regulator), Is.True);
            Assert.That(regulator.Kind, Is.EqualTo(UtilityKind.Gas));
            Assert.That(regulator.Layer, Is.EqualTo(UtilityLayer.GasDistribution), "the distribution operator runs it");
            Assert.That(regulator.Capacity, Is.GreaterThanOrEqualTo(UtilityCatalog.Line("gas.pipe_200").Capacity), "it can fill the largest main");
            Assert.That(regulator.CostCents, Is.GreaterThan(0));
            Assert.That(UtilityCosts.UpkeepBp(regulator), Is.GreaterThan(0));

            Assert.That(GasPressure.IsSource(UtilityCatalog.Facility("gas.city_gate")), Is.True);
            Assert.That(GasPressure.IsRegulator(UtilityCatalog.Facility("gas.city_gate")), Is.False);
            Assert.That(GasPressure.IsRegulator(UtilityCatalog.Facility("power.transformer")), Is.False, "a power transformer is not a gas regulator");
        }

        [Test]
        public void GasPowerPlantsNeedThePipelineAndBoilersTakeTheMains()
        {
            foreach (string id in new[] { "power.gas_ccgt", "power.gas_peaker" })
            {
                FacilityType plant = UtilityCatalog.Facility(id);
                Assert.That(GasPressure.NeedsTransmission(plant), Is.True, id);
                Assert.That(GasPressure.MayTake(plant, GasPressureTier.Transmission), Is.True, id);
                Assert.That(GasPressure.MayTake(plant, GasPressureTier.Distribution), Is.False, $"{id}: a 4 bar main cannot feed its turbines");
            }

            FacilityType boiler = UtilityCatalog.Facility("heat.boiler_plant");
            Assert.That(GasPressure.NeedsTransmission(boiler), Is.False);
            Assert.That(GasPressure.MayTake(boiler, GasPressureTier.Distribution), Is.True);
            Assert.That(GasPressure.MayTake(boiler, GasPressureTier.Transmission), Is.True);
            Assert.That(GasPressure.NeedsTransmission(UtilityCatalog.Facility("power.coal")), Is.False);
        }

        [Test]
        public void OnlyIndustryTapsThePipelineDirectly()
        {
            Assert.That(GasPressure.MayTapTransmission(ConsumerCategory.Industrial), Is.True);
            Assert.That(GasPressure.MayTapTransmission(ConsumerCategory.Residential), Is.False);
            Assert.That(GasPressure.MayTapTransmission(ConsumerCategory.Commercial), Is.False);
            Assert.That(GasPressure.MayTapTransmission(ConsumerCategory.Public), Is.False);
        }

        [Test]
        public void IndustryBurnsProcessGasThatFollowsItsShifts()
        {
            long monday = GameCalendar.ToMilliseconds(2027, 3, 1, 0);
            Assert.That(DemandModel.DayOfWeek(monday), Is.EqualTo(0), "1 March 2027 is a Monday");
            const int jobs = 100;

            long week = 0;
            int samples = 0;
            for (long t = monday; t < monday + 7 * GameCalendar.MsPerDay; t += GameCalendar.MsPerMinute * 30)
            {
                week += GasPressure.ProcessWatts(ConsumerCategory.Industrial, jobs, t);
                samples++;
            }

            Assert.That(week / samples, Is.EqualTo(jobs * GasPressure.ProcessWattsPerJob).Within(jobs * GasPressure.ProcessWattsPerJob / 50), "a week averages the figure per job");

            long night = GasPressure.ProcessWatts(ConsumerCategory.Industrial, jobs, monday + 3 * GameCalendar.MsPerHour);
            long day = GasPressure.ProcessWatts(ConsumerCategory.Industrial, jobs, monday + 10 * GameCalendar.MsPerHour);
            long sunday = GasPressure.ProcessWatts(ConsumerCategory.Industrial, jobs, monday + 6 * GameCalendar.MsPerDay + 10 * GameCalendar.MsPerHour);
            Assert.That(day, Is.GreaterThan(night), "two shifts by day");
            Assert.That(sunday, Is.LessThan(day), "less at the weekend");
            Assert.That(GasPressure.ProcessWatts(ConsumerCategory.Industrial, jobs, monday), Is.EqualTo(GasPressure.ProcessWatts(ConsumerCategory.Industrial, jobs, monday)), "the same every time");

            Assert.That(GasPressure.ProcessWatts(ConsumerCategory.Residential, jobs, monday), Is.Zero);
            Assert.That(GasPressure.ProcessWatts(ConsumerCategory.Commercial, jobs, monday), Is.Zero);
            Assert.That(GasPressure.ProcessWatts(ConsumerCategory.Industrial, 0, monday), Is.Zero);
        }

        [Test]
        public void ABuildingBurnsItsHeatCookingAndProcessGas()
        {
            var cold = new WeatherSample(50, 500);
            long monday = GameCalendar.ToMilliseconds(2027, 3, 1, 10);
            Assert.That(GasPressure.BuildingWatts(ConsumerCategory.Residential, 10, 10, cold, true, monday),
                Is.EqualTo(DemandModel.GasWatts(ConsumerCategory.Residential, 10, cold, true)), "homes: heat and cooking only");
            long factory = GasPressure.BuildingWatts(ConsumerCategory.Industrial, 100, 100, cold, true, monday);
            Assert.That(factory, Is.EqualTo(DemandModel.GasWatts(ConsumerCategory.Industrial, 100, cold, true) + GasPressure.ProcessWatts(ConsumerCategory.Industrial, 100, monday)));
            Assert.That(GasPressure.BuildingWatts(ConsumerCategory.Industrial, 100, 100, cold, false, monday), Is.GreaterThan(0), "district heat warms it, its kilns still burn gas");
        }

        /// <summary>A city gate on a pipeline, and a main with homes some way off: the two meet at a joint.</summary>
        static (UtilityGraph g, int high, int low, int homes) Joint(long homesWatts)
        {
            var g = new UtilityGraph(UtilityKind.Gas);
            int gate = g.AddNode(0);
            int high = g.AddNode(0);   // the joint's pipeline node
            int low = g.AddNode(0);    // the same joint's mains node
            int street = g.AddNode(0);
            g.AddSource(gate, 200_000_000);
            g.AddLine(gate, high, UtilityCatalog.Line("gas.steel_300").Capacity, 2000);
            g.AddLine(low, street, UtilityCatalog.Line("gas.pipe_200").Capacity, 500);
            int homes = g.AddConsumer(street, homesWatts);
            return (g, high, low, homes);
        }

        [Test]
        public void ThePipelineFeedsTheMainsOnlyThroughARegulator()
        {
            (UtilityGraph g, int high, int low, int homes) = Joint(5_000_000);
            Assert.That(PowerSolver.Solve(g, 0).Consumer[homes], Is.Not.EqualTo(PowerService.On), "a joint alone does not bring the pressure down");

            (g, high, low, homes) = Joint(5_000_000);
            GasPressure.AddRegulator(g, high, low, UtilityCatalog.Facility(GasPressure.RegulatorTypeId).Capacity);
            PowerResult r = PowerSolver.Solve(g, 0);
            Assert.That(r.Consumer[homes], Is.EqualTo(PowerService.On), "through a regulating station");
            Assert.That(r.TotalServed, Is.EqualTo(5_000_000L));
        }

        [Test]
        public void ARegulatorPassesNoMoreThanItsCapacity()
        {
            (UtilityGraph g, int high, int low, int homes) = Joint(30_000_000);
            GasPressure.AddRegulator(g, high, low, 20_000_000);
            PowerResult r = PowerSolver.Solve(g, 0);
            Assert.That(r.Consumer[homes], Is.Not.EqualTo(PowerService.On), "30 MW asked of a 20 MW station");
            Assert.That(r.TotalServed, Is.LessThanOrEqualTo(20_000_000L));
        }
    }
}
