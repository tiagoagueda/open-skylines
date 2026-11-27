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
    /// <summary>
    /// Wind farms on the utility system (issue #43), on a real ECS world with
    /// no map (flat ground, the stand-in wind): turbines cabled to a substation
    /// on the grid power a town; one without a cable gives nothing.
    /// </summary>
    public class WindFarmSystemTests
    {
        World m_World;
        UtilitySystem m_System;
        EntityManager Em => m_World.EntityManager;

        [SetUp]
        public void SetUp()
        {
            m_World = new World("Wind Farm Test World");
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

        void Cable(string type, float3 a, float3 b)
        {
            var line = new BuildUtilityLineCommand(type, a, b, editor: true);
            Apply(line);
            Assert.That(line.Built, Is.Not.EqualTo(Entity.Null), line.Reason);
        }

        [Test]
        public void TurbinesCabledToASubstationOnTheGridPowerTheTown()
        {
            // A town with low-voltage cables under its roads and a transformer kiosk, but no grid connection.
            Apply(new BuildRoadGridCommand(float3.zero, 2, 100f));
            foreach (float line in new[] { -100f, 0f, 100f })
            {
                foreach (float mid in new[] { -50f, 50f })
                {
                    Apply(new LayRoadUtilityCommand(new float3(mid, 0, line), UtilityKind.Power, 4));
                    Apply(new LayRoadUtilityCommand(new float3(line, 0, mid), UtilityKind.Power, 4));
                }
            }

            Place("power.transformer", new float3(-110, 0, -110));
            Entity homes = Place("demand.homes", new float3(-50, 0, -50));

            // The farm: a 30/15 kV substation (15 kV side west, 30 kV side east), two turbines cabled to it, one not.
            Entity substation = Place("power.wind_substation_mv", new float3(-400, 0, -110));
            Entity first = Place("power.wind_turbine", new float3(-400, 0, -500));
            Entity second = Place("power.wind_turbine", new float3(-400, 0, -900));
            Entity alone = Place("power.wind_turbine", new float3(-900, 0, -500));
            Cable(WindFarms.ArrayCableId, new float3(-400, 0, -500), new float3(-392.5f, 0, -110));
            Cable(WindFarms.ArrayCableId, new float3(-400, 0, -900), new float3(-400, 0, -500));
            Cable("power.mv_overhead", new float3(-407.5f, 0, -110), new float3(-111.2f, 0, -110));

            m_System.SolveNow();

            Assert.That(Em.GetComponentData<UtilityService>(homes).Power, Is.EqualTo(PowerService.On), "the wind powers the town");
            Assert.That(UtilityStatus.Facilities[first].Output, Is.GreaterThan(0));
            Assert.That(UtilityStatus.Facilities[second].Available, Is.GreaterThan(0));
            Assert.That(UtilityStatus.Facilities[alone].Output, Is.EqualTo(0), "no cable to the substation: nowhere to send its power");

            WindFarmSummary farm = UtilityStatus.WindFarms[substation];
            Assert.That(farm.Turbines, Is.EqualTo(2));
            Assert.That(farm.RatedWatts, Is.EqualTo(6_000_000));
            Assert.That(farm.OutputWatts, Is.GreaterThan(0));
        }

        [Test]
        public void TurbinesKeepTheirDistanceAndTheirGround()
        {
            Place("power.wind_turbine", new float3(0, 0, 0));
            var tooClose = new PlaceUtilityFacilityCommand("power.wind_turbine", new float3(200, 0, 0), 0f, editor: true);
            Apply(tooClose);
            Assert.That(tooClose.Placed, Is.EqualTo(Entity.Null));
            Assert.That(tooClose.Reason, Does.Contain("wind turbine"));

            Place("power.wind_turbine", new float3(320, 0, 0));
        }
    }
}
