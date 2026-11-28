using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>Where lorries may drive (issue #166, <see cref="LorryRules"/>).</summary>
    public class LorryRulesTests
    {
        [TearDown]
        public void Reset() => LorryRules.Current = null;

        static LorryRules MotorwaysFromThree() => LorryRules.From(c => c == RoadClass.Motorway ? 3 : (int?)null);

        [Test]
        public void TheOvertakingLaneIsClosedFromTheClassesLaneCount()
        {
            LorryRules rules = MotorwaysFromThree();
            Assert.That(rules.OffsideBanFrom(RoadClass.Motorway), Is.EqualTo(3));
            Assert.That(rules.OffsideBanFrom(RoadClass.Trunk), Is.EqualTo(0));
            Assert.That(rules.KeepsOut(RoadClass.Motorway, 0, 3), Is.True, "the offside lane of three");
            Assert.That(rules.KeepsOut(RoadClass.Motorway, 1, 3), Is.False);
            Assert.That(rules.KeepsOut(RoadClass.Motorway, 2, 3), Is.False, "the kerbside lane");
            Assert.That(rules.KeepsOut(RoadClass.Motorway, 0, 2), Is.False, "two lanes: both stay open");
            Assert.That(rules.KeepsOut(RoadClass.Trunk, 0, 4), Is.False, "no rule on trunk roads");
        }

        [Test]
        public void ALaneCountUnderTwoNeverClosesTheOnlyLane()
        {
            LorryRules rules = LorryRules.From(c => 1);
            Assert.That(rules.OffsideBanFrom(RoadClass.Local), Is.EqualTo(0));
            Assert.That(rules.KeepsOut(RoadClass.Local, 0, 1), Is.False);
            Assert.That(LorryRules.From(null).KeepsOut(RoadClass.Motorway, 0, 4), Is.False);
            Assert.That(LorryRules.From(c => 3).OffsideBanFrom(RoadClass.Footway), Is.EqualTo(0), "footways carry no lorries");
        }

        [Test]
        public void TheLaneMaskLosesLorriesOnlyOnAClosedDrivingLane()
        {
            VehicleMask road = VehicleMask.RoadVehicles & ~VehicleMask.Bike;
            Assert.That(LorryRules.AllowedOn(road, LaneType.Driving, RoadClass.Motorway, 0, 3), Is.EqualTo(road), "no rules in force: unchanged");

            LorryRules.Current = MotorwaysFromThree();
            Assert.That(LorryRules.AllowedOn(road, LaneType.Driving, RoadClass.Motorway, 0, 3), Is.EqualTo(road & ~VehicleMask.Lorry));
            Assert.That(LorryRules.AllowedOn(road, LaneType.Driving, RoadClass.Motorway, 1, 3), Is.EqualTo(road));
            Assert.That(LorryRules.AllowedOn(VehicleMask.Bus | VehicleMask.Taxi, LaneType.Bus, RoadClass.Motorway, 0, 3),
                Is.EqualTo(VehicleMask.Bus | VehicleMask.Taxi), "bus lanes are not counted");
        }
    }
}
