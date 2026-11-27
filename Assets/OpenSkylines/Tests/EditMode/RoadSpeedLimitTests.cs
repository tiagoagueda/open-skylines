using NUnit.Framework;
using OpenSkylines.Core;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation.Traffic;
using Unity.Mathematics;

namespace OpenSkylines.Tests
{
    /// <summary>The ruleset's speed limits per road class on new roads, and the heavy-vehicle limit in traffic.</summary>
    public class RoadSpeedLimitTests
    {
        static RoadSpeedRules Portugal() => RoadSpeedRules.From(c => c switch
        {
            RoadClass.Local => (40, 40),
            RoadClass.Rural => (90, 80),
            RoadClass.Trunk => (90, 80),
            RoadClass.Motorway => (130, 90),
            _ => null,
        });

        [TearDown]
        public void Reset() => RoadSpeedRules.Current = null;

        [Test]
        public void NewRoadsTakeTheClassLimit()
        {
            Assert.That(RoadPresets.Get(RoadPresets.Motorway).SpeedLimit * 3.6f, Is.EqualTo(120f).Within(0.01f), "no ruleset: the preset's own");
            RoadSpeedRules.Current = Portugal();
            Assert.That(RoadPresets.Get(RoadPresets.Motorway).SpeedLimit * 3.6f, Is.EqualTo(130f).Within(0.01f));
            Assert.That(RoadPresets.Get(RoadPresets.LocalStreet).SpeedLimit * 3.6f, Is.EqualTo(40f).Within(0.01f));
            Assert.That(RoadPresets.Get(RoadPresets.Motorway, Core.Setup.TrafficSide.Left).SpeedLimit * 3.6f, Is.EqualTo(130f).Within(0.01f));
        }

        [Test]
        public void SignedPresetsAndTrackKeepTheirOwnLimit()
        {
            RoadSpeedRules.Current = Portugal();
            Assert.That(RoadPresets.Get(RoadPresets.NarrowStreet).SpeedLimit * 3.6f, Is.EqualTo(30f).Within(0.01f));
            Assert.That(RoadPresets.Get(RoadPresets.Expressway).SpeedLimit * 3.6f, Is.EqualTo(100f).Within(0.01f));
            Assert.That(RoadPresets.Get(RoadPresets.TramTrack).SpeedLimit * 3.6f, Is.EqualTo(50f).Within(0.01f), "tram track on its own right of way");
            Assert.That(RoadPresets.Get(RoadPresets.Footpath).SpeedLimit * 3.6f, Is.EqualTo(6f).Within(0.01f));
            CrossSection bridge = RoadPresets.Get(RoadPresets.Motorway).WithSpeedLimit(70f / 3.6f);
            Assert.That(bridge.SpeedLimit * 3.6f, Is.EqualTo(70f).Within(0.01f), "an explicit limit stays");
        }

        static TrafficNetwork MotorwayTraffic(float limit)
        {
            var input = new NetworkInput();
            input.Nodes.Add(new NetworkInput.Node { Position = float3.zero });
            input.Nodes.Add(new NetworkInput.Node { Position = new float3(500, 0, 0) });
            CrossSection section = RoadPresets.Get(RoadPresets.Motorway);
            if (limit > 0f)
            {
                section = section.WithSpeedLimit(limit);
            }

            input.Segments.Add(new NetworkInput.Segment { Key = 1, Start = 0, End = 1, Curve = Bezier3.Line(float3.zero, new float3(500, 0, 0)), Section = section });
            input.ShapeJunctions();
            return TrafficNetworkAdapter.Build(LaneNetworkBuilder.Build(input)).Network;
        }

        [Test]
        public void LorriesAndBusesKeepToTheHeavyLimit()
        {
            RoadSpeedRules.Current = Portugal();
            TrafficNetwork network = MotorwayTraffic(0f);
            int lane = -1;
            for (int i = 0; i < network.Lanes.Count; i++)
            {
                if (network.Lanes[i].Kind == LaneKind.Driving)
                {
                    lane = i;
                    break;
                }
            }

            Assert.That(lane, Is.GreaterThanOrEqualTo(0));
            float factor = network.Lanes[lane].SpeedLimit / (130f / 3.6f);
            Assert.That(network.SpeedLimitOf(lane, TravelMode.Car, false) * 3.6f, Is.EqualTo(130f * factor).Within(0.05f));
            Assert.That(network.SpeedLimitOf(lane, TravelMode.Car, true) * 3.6f, Is.EqualTo(90f * factor).Within(0.05f));
            Assert.That(network.SpeedLimitOf(lane, TravelMode.Bus, true) * 3.6f, Is.EqualTo(90f * factor).Within(0.05f));

            TrafficNetwork bridge = MotorwayTraffic(70f / 3.6f);
            float limit = bridge.SpeedLimitOf(lane, TravelMode.Car, false);
            Assert.That(bridge.SpeedLimitOf(lane, TravelMode.Car, true), Is.EqualTo(limit), "a road signed lower holds for everyone");
        }

        [Test]
        public void WhichVehiclesAreHeavy()
        {
            Assert.That(AgentProfile.Car.IsHeavy(TravelMode.Car), Is.False);
            Assert.That(TrafficFreightCarrier.Van.IsHeavy(TravelMode.Car), Is.False);
            Assert.That(AgentProfile.Truck.IsHeavy(TravelMode.Car), Is.True);
            Assert.That(TrafficFreightCarrier.Articulated.IsHeavy(TravelMode.Car), Is.True);
            Assert.That(AgentProfile.Bus.IsHeavy(TravelMode.Bus), Is.True);
            Assert.That(AgentProfile.Tram.IsHeavy(TravelMode.Tram), Is.False);
            Assert.That(AgentProfile.Bike.IsHeavy(TravelMode.Bike), Is.False);
        }
    }
}
