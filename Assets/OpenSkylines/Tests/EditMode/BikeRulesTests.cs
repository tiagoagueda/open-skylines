using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Where cyclists may ride and which way they prefer (issue #174).</summary>
    public class BikeRulesTests
    {
        [Test]
        public void BikesKeepOffMotorwaysButNotOtherRoads()
        {
            Assert.That(BikeRules.AllowedOn(LaneType.Driving, RoadClass.Local) & VehicleMask.Bike, Is.EqualTo(VehicleMask.Bike));
            Assert.That(BikeRules.AllowedOn(LaneType.Driving, RoadClass.Trunk) & VehicleMask.Bike, Is.EqualTo(VehicleMask.Bike));
            Assert.That(BikeRules.AllowedOn(LaneType.Driving, RoadClass.Motorway) & VehicleMask.Bike, Is.EqualTo(VehicleMask.None));
            Assert.That(BikeRules.AllowedOn(LaneType.Shoulder, RoadClass.Motorway) & VehicleMask.Bike, Is.EqualTo(VehicleMask.None));
            Assert.That(BikeRules.AllowedOn(LaneType.Biking, RoadClass.Motorway), Is.EqualTo(VehicleMask.Bike), "a cycle track of its own stays open");
            Assert.That(BikeRules.AllowedOn(LaneType.Driving, RoadClass.Motorway) & VehicleMask.Car, Is.EqualTo(VehicleMask.Car));
        }

        [Test]
        public void MixedTrafficWeighsMoreTheFasterTheCars()
        {
            Assert.That(BikeRules.MixedTrafficFactor(true, 90f / 3.6f), Is.EqualTo(1f));
            Assert.That(BikeRules.MixedTrafficFactor(false, 20f / 3.6f), Is.EqualTo(1f).Within(1e-5f));
            Assert.That(BikeRules.MixedTrafficFactor(false, 30f / 3.6f), Is.EqualTo(1.15f).Within(1e-4f));
            Assert.That(BikeRules.MixedTrafficFactor(false, 50f / 3.6f), Is.EqualTo(1.45f).Within(1e-4f));
            Assert.That(BikeRules.MixedTrafficFactor(false, 200f / 3.6f), Is.EqualTo(BikeRules.MaxMixedFactor));
        }

        [Test]
        public void CycleLaneShareIsTheShareOfMetres()
        {
            Assert.That(BikeRules.CycleLaneShare(0, 0), Is.EqualTo(0));
            Assert.That(BikeRules.CycleLaneShare(300, 100), Is.EqualTo(0.75).Within(1e-9));
        }
    }
}
