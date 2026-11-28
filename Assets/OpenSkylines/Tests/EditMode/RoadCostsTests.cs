using NUnit.Framework;
using OpenSkylines.Commands;
using OpenSkylines.Core.Networks;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Transport;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Road prices from cross-sections, and who may build, change and remove which roads.</summary>
    public class RoadCostsTests
    {
        [TearDown]
        public void TearDown() => RoadCostRules.Current = null;

        [Test]
        public void QuantitiesComeFromTheCrossSection()
        {
            CrossSection serviced = RoadPresets.Get(RoadPresets.ServicedStreet);
            RoadCostQuantities q = RoadCosts.Quantities(serviced, 100.0);
            Assert.That(q.Class, Is.EqualTo(RoadClass.Local));
            Assert.That(q.Lines[(UtilityKind.Water, false)], Is.EqualTo(100.0).Within(1e-6));
            Assert.That(q.Lines[(UtilityKind.Sewage, false)], Is.EqualTo(100.0).Within(1e-6));
            Assert.That(q.Lines.ContainsKey((UtilityKind.Power, true)), Is.False);

            double area = 0;
            foreach (double a in q.Area.Values) area += a;
            Assert.That(area, Is.EqualTo(serviced.TotalWidth * 100.0).Within(1e-3));

            RoadCostEstimate bare = RoadCosts.Build(RoadPresets.Get(RoadPresets.LocalStreet), 100.0);
            RoadCostEstimate full = RoadCosts.Build(serviced, 100.0);
            Assert.That(full[RoadCostItem.Utilities], Is.GreaterThan(0));
            Assert.That(full.Total, Is.GreaterThan(bare.Total));
        }

        [Test]
        public void TramStreetsPayForTrackAndWires()
        {
            RoadCostEstimate tram = RoadCosts.Build(RoadPresets.Get(RoadPresets.TramStreet), 100.0);
            Assert.That(tram[RoadCostItem.TramTrack], Is.GreaterThan(0));
            RoadCostEstimate trolleybus = RoadCosts.Build(RoadPresets.Get(RoadPresets.TrolleybusAvenue), 100.0);
            Assert.That(trolleybus[RoadCostItem.Wires], Is.EqualTo(2 * 100 * RoadCostRules.Current.TrolleybusWirePerMetreCents));
        }

        [Test]
        public void ChargingBaysPayForTheirChargers()
        {
            CrossSection street = KerbParkingChoices.SetCharger(RoadPresets.Get(RoadPresets.LocalStreetParking), ChargerKind.DcFast);
            RoadCostQuantities q = RoadCosts.Quantities(street, 100.0);
            Assert.That(q.ChargePoints, Is.EqualTo(street.Kerb.EvCharging * 2));
            Assert.That(RoadCosts.Build(street, 100.0)[RoadCostItem.Chargers], Is.EqualTo(q.ChargePoints * 3_500_000L));
        }

        [Test]
        public void OnlyTheStateBuildsTrunkRoadsAndMotorways()
        {
            var curve = Bezier3.Line(new float3(0, 0, 0), new float3(100, 0, 0));
            Assert.That(new BuildRoadCommand(curve, RoadPresets.Get(RoadPresets.LocalStreet)).Permission, Is.EqualTo(Permissions.RoadsBuild));
            Assert.That(new BuildRoadCommand(curve, RoadPresets.Get(RoadPresets.Motorway)).Permission, Is.EqualTo(Permissions.StateRoads));
            Assert.That(new BuildRoadCommand(curve, RoadPresets.Get(RoadPresets.TrunkRoad)).Permission, Is.EqualTo(Permissions.StateRoads));
            Assert.That(new BuildRoadCommand(curve, RoadPresets.Get(RoadPresets.Expressway)).Permission, Is.EqualTo(Permissions.StateRoads));

            // A ruleset can hand a class to the municipality.
            RoadCostRules rules = RoadCostRules.Default();
            rules.Owners[(int)RoadClass.Trunk] = TransportOwner.Municipal;
            RoadCostRules.Current = rules;
            Assert.That(new BuildRoadCommand(curve, RoadPresets.Get(RoadPresets.TrunkRoad)).Permission, Is.EqualTo(Permissions.RoadsBuild));
        }

        [Test]
        public void TheStatesRailwaysNeedStateRail()
        {
            // Issue #329: main lines are the state's under the default rail rules, and need state.rail, not state.roads.
            var curve = Bezier3.Line(new float3(0, 0, 0), new float3(100, 0, 0));
            Core.Rail.RailRules rail = Core.Rail.RailRules.Current;
            CrossSection heavy = RoadPresets.Get(Core.Rail.RailPresets.DefaultId(Core.Rail.RailKind.Heavy, 2, Core.Rail.Electrification.Overhead, rail));
            CrossSection metro = RoadPresets.Get(Core.Rail.RailPresets.DefaultId(Core.Rail.RailKind.Metro, 2, Core.Rail.Electrification.ThirdRail, rail));
            Assert.That(heavy, Is.Not.Null);
            Assert.That(metro, Is.Not.Null);
            Assert.That(RoadCosts.IsRail(heavy), Is.True);
            Assert.That(RoadCosts.IsRail(RoadPresets.Get(RoadPresets.Motorway)), Is.False);
            Assert.That(RoadCosts.IsRail(RailSections.GaugeChanger()), Is.True);
            Assert.That(new BuildRoadCommand(curve, heavy).Permission, Is.EqualTo(Permissions.StateRail));
            Assert.That(new BuildRoadCommand(curve, metro).Permission, Is.EqualTo(Permissions.RoadsBuild), "the municipality's metro");
            Assert.That(RoadCosts.StatePermission(RoadPresets.Get(RoadPresets.Motorway)), Is.EqualTo(Permissions.StateRoads));
            Assert.That(RoadCosts.PermissionFor(heavy, null), Is.EqualTo(Permissions.StateRail));
            Assert.That(RoadCosts.PermissionFor(metro, null), Is.Null);
        }

        [Test]
        public void ChangingOrRemovingAStateRoadNeedsTheState()
        {
            using var world = new World("road costs");
            EntityManager em = world.EntityManager;
            OpenSkylines.Simulation.Roads.RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 0), new float3(200, 0, 0)),
                RoadPresets.Get(RoadPresets.TrunkRoad), Core.Terrain.TerraformContext.ScenarioEditor, out _);
            OpenSkylines.Simulation.Roads.RoadNetworkEditor.BuildRoad(em, Bezier3.Line(new float3(0, 0, 300), new float3(200, 0, 300)),
                RoadPresets.Get(RoadPresets.LocalStreet), Core.Terrain.TerraformContext.ScenarioEditor, out _);

            var onTrunk = new float3(100, 0, 0);
            var onLocal = new float3(100, 0, 300);
            Assert.That(CommandPermissions.For(new BulldozeRoadCommand(onTrunk), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new BulldozeRoadCommand(onLocal), em), Is.EqualTo(Permissions.RoadsDemolish));
            Assert.That(CommandPermissions.For(new SetCrossSectionCommand(onTrunk, RoadPresets.Get(RoadPresets.LocalStreet)), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new SetCrossSectionCommand(onLocal, RoadPresets.Get(RoadPresets.Motorway)), em), Is.EqualTo(Permissions.StateRoads));
            Assert.That(CommandPermissions.For(new SetCrossSectionCommand(onLocal, RoadPresets.Get(RoadPresets.Avenue)), em), Is.EqualTo(Permissions.RoadsBuild));
        }

        [Test]
        public void RebuildingWithTheSameLayoutCostsNothing()
        {
            CrossSection street = RoadPresets.Get(RoadPresets.LocalStreet);
            Assert.That(RoadCosts.Upgrade(street, street.Clone(), 100.0).Total, Is.Zero);
            Assert.That(RoadCosts.Upgrade(street, RoadPresets.Get(RoadPresets.Avenue), 100.0).Total, Is.GreaterThan(0));
        }
    }
}
