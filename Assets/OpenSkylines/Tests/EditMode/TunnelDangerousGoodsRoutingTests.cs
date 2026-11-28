using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Core.Transport;
using OpenSkylines.Core.Underground;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>Dangerous goods kept out of road tunnels in the lanes and routes (issue #235).</summary>
    public class TunnelDangerousGoodsRoutingTests
    {
        [Test]
        public void CodesAndCategoriesAreVehicleClassBits()
        {
            Assert.That(DangerousGoodsClasses.Of(AdrTunnelCode.None), Is.EqualTo(VehicleClasses.None));
            Assert.That(DangerousGoodsClasses.Of(AdrTunnelCode.B), Is.EqualTo(VehicleClasses.DangerousB));
            Assert.That(DangerousGoodsClasses.Of(AdrTunnelCode.E), Is.EqualTo(VehicleClasses.DangerousE));
            Assert.That(DangerousGoodsClasses.ClosedIn(TunnelAdr.A), Is.EqualTo(VehicleClasses.None));
            Assert.That(DangerousGoodsClasses.ClosedIn(TunnelAdr.D), Is.EqualTo(VehicleClasses.DangerousB | VehicleClasses.DangerousC | VehicleClasses.DangerousD));
            Assert.That(DangerousGoodsClasses.ClosedIn(TunnelAdr.E), Is.EqualTo(VehicleClasses.Dangerous));
            Assert.That(DangerousGoodsClasses.CodeOf(VehicleClasses.Lorry | VehicleClasses.DangerousD), Is.EqualTo(AdrTunnelCode.D));
            Assert.That(DangerousGoodsClasses.CodeOf(VehicleClasses.Lorry), Is.EqualTo(AdrTunnelCode.None));
        }

        [Test]
        public void AFuelLorryKeepsItsLorryClass()
        {
            AgentProfile tanker = TrafficFreightCarrier.ProfileOf(DeliveryVehicle.ArticulatedLorry, AdrTunnelCode.D);
            Assert.That(tanker.Class, Is.EqualTo(VehicleClasses.Lorry | VehicleClasses.DangerousD));
            Assert.That(tanker.IsHeavy(TravelMode.Car), Is.True, "still a lorry for speed limits, wear and noise");
            Assert.That(TrafficFreightCarrier.ProfileOf(DeliveryVehicle.ArticulatedLorry, AdrTunnelCode.D), Is.SameAs(tanker), "one profile for all");
            Assert.That(TrafficFreightCarrier.ProfileOf(DeliveryVehicle.ArticulatedLorry, AdrTunnelCode.None), Is.SameAs(TrafficFreightCarrier.ProfileOf(DeliveryVehicle.ArticulatedLorry)));
            Assert.That(TrafficFreightCarrier.ProfileOf(DeliveryVehicle.Van, AdrTunnelCode.B).Class, Is.EqualTo(VehicleClasses.Car | VehicleClasses.DangerousB), "a van stays a car");
        }

        [Test]
        public void LiquidsAndDangerousGoodsGoInTankLorriesAndVansAreDrawnAsVans()
        {
            AgentProfile fuel = TrafficFreightCarrier.ProfileOf(DeliveryVehicle.RigidLorry, AdrTunnelCode.D, Core.Economy.CargoClass.Liquid);
            Assert.That(fuel.AssetKey, Is.EqualTo(TrafficFreightCarrier.TankLorryAsset));
            Assert.That(fuel, Is.SameAs(TrafficFreightCarrier.ProfileOf(DeliveryVehicle.RigidLorry, AdrTunnelCode.D)), "a dangerous load is in a tank whatever its cargo");
            AgentProfile artic = TrafficFreightCarrier.ProfileOf(DeliveryVehicle.ArticulatedLorry, AdrTunnelCode.D, Core.Economy.CargoClass.Liquid);
            Assert.That(artic.AssetKey, Is.Null, "the tank lorry is a 10 m rigid one; an articulated tanker keeps the articulated lorries");
            Assert.That(artic.Class, Is.EqualTo(VehicleClasses.Lorry | VehicleClasses.DangerousD));
            AgentProfile milk = TrafficFreightCarrier.ProfileOf(DeliveryVehicle.RigidLorry, AdrTunnelCode.None, Core.Economy.CargoClass.Liquid);
            Assert.That(milk.AssetKey, Is.EqualTo(TrafficFreightCarrier.TankLorryAsset));
            Assert.That(milk.Class, Is.EqualTo(VehicleClasses.Lorry), "drives as a plain lorry");
            Assert.That(milk.Length, Is.EqualTo(AgentProfile.Truck.Length));
            Assert.That(TrafficFreightCarrier.ProfileOf(DeliveryVehicle.RigidLorry, AdrTunnelCode.None, Core.Economy.CargoClass.General), Is.SameAs(AgentProfile.Truck));

            AgentProfile gasVan = TrafficFreightCarrier.ProfileOf(DeliveryVehicle.Van, AdrTunnelCode.B, Core.Economy.CargoClass.Gas);
            Assert.That(gasVan.AssetKey, Is.Null, "a van carries bottles, not a tank");
            Assert.That(Presentation.Traffic.TrafficPresenter.RoleFor(gasVan), Is.EqualTo(new[] { "van" }));
            Assert.That(Presentation.Traffic.TrafficPresenter.RoleFor(TrafficFreightCarrier.Van), Is.EqualTo(new[] { "van" }));
            Assert.That(TrafficFreightCarrier.Van.ClassFor(TravelMode.Car), Is.EqualTo(VehicleClasses.Car), "still drives as a car");
            Assert.That(Presentation.Traffic.TrafficPresenter.RoleFor(fuel), Is.EqualTo(new[] { "lorry", "van" }), "the ordinary lorries while the tank lorry is not in the catalog");
        }

        [Test]
        public void RailwayRolesAreLookedUpOnRail()
        {
            Assert.That(Presentation.Traffic.TrafficPresenter.ModeOf("tram"), Is.EqualTo(Core.Assets.VehicleMode.Rail));
            Assert.That(Presentation.Traffic.TrafficPresenter.ModeOf("train"), Is.EqualTo(Core.Assets.VehicleMode.Rail));
            Assert.That(Presentation.Traffic.TrafficPresenter.ModeOf("car"), Is.EqualTo(Core.Assets.VehicleMode.Road));
            Assert.That(Presentation.Traffic.TrafficPresenter.ModeOf("trolleybus"), Is.EqualTo(Core.Assets.VehicleMode.Road));
        }

        /// <summary>A lane in from the west to A, then east to C through a tunnel of <paramref name="category"/> (400 m), or round by D (about 720 m).</summary>
        static (TrafficNetwork network, int approach, int tunnel, int detour, int beyond) Town(TunnelAdr category)
        {
            var b = new TrafficNetworkBuilder();
            int w = b.AddIntersection(new float3(-200, 0, 0));
            int a = b.AddIntersection(new float3(0, 0, 0));
            int c = b.AddIntersection(new float3(400, 0, 0));
            int d = b.AddIntersection(new float3(200, 0, 300));
            int e = b.AddIntersection(new float3(600, 0, 0));
            int approach = b.AddLane(LaneKind.Driving, w, a, new Polyline(new float3(-200, 0, 0), new float3(-5, 0, 0)), 14f, 1);
            int tunnel = b.AddLane(LaneKind.Driving, a, c, new Polyline(new float3(5, 0, 0), new float3(395, 0, 0)), 14f, 2);
            int detour = b.AddLane(LaneKind.Driving, a, d, new Polyline(new float3(5, 0, 5), new float3(197, 0, 297)), 14f, 3);
            int back = b.AddLane(LaneKind.Driving, d, c, new Polyline(new float3(203, 0, 297), new float3(395, 0, 5)), 14f, 4);
            int beyond = b.AddLane(LaneKind.Driving, c, e, new Polyline(new float3(405, 0, 0), new float3(600, 0, 0)), 14f, 5);
            b.AddTurn(approach, tunnel);
            b.AddTurn(approach, detour);
            b.AddTurn(detour, back);
            b.AddTurn(tunnel, beyond);
            b.AddTurn(back, beyond);
            VehicleClasses closed = DangerousGoodsClasses.ClosedIn(category);
            if (closed != VehicleClasses.None)
            {
                b.SetLaneClosedTo(tunnel, closed);
            }

            return (b.Build(), approach, tunnel, detour, beyond);
        }

        static bool Uses(Route route, int lane) => route.Steps.Any(s => s.Traversable == lane);

        [Test]
        public void AFuelTankerGoesRoundATunnelOfCategoryDButNotC()
        {
            VehicleClasses tanker = VehicleClasses.Lorry | VehicleClasses.DangerousD;
            (TrafficNetwork network, int approach, int tunnel, int detour, int beyond) = Town(TunnelAdr.D);
            var finder = new Pathfinder(network);
            Route lorry = finder.Find(TravelMode.Car, 14f, approach, 10f, beyond, 100f, null, null, VehicleClasses.Lorry);
            Assert.That(lorry, Is.Not.Null);
            Assert.That(Uses(lorry, tunnel), Is.True, "an ordinary lorry takes the tunnel");

            Route fuel = finder.Find(TravelMode.Car, 14f, approach, 10f, beyond, 100f, null, null, tanker);
            Assert.That(fuel, Is.Not.Null);
            Assert.That(Uses(fuel, tunnel), Is.False, "a fuel tanker goes round");
            Assert.That(Uses(fuel, detour), Is.True);

            (TrafficNetwork openNetwork, int approachC, int tunnelC, _, int beyondC) = Town(TunnelAdr.C);
            Route throughC = new Pathfinder(openNetwork).Find(TravelMode.Car, 14f, approachC, 10f, beyondC, 100f, null, null, tanker);
            Assert.That(throughC, Is.Not.Null);
            Assert.That(Uses(throughC, tunnelC), Is.True, "category C lets fuel through");
        }
    }
}
