using NUnit.Framework;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;

namespace OpenSkylines.Tests
{
    /// <summary>Speed limits per road class from the ruleset: the Unity-free parts.</summary>
    public class RoadSpeedRulesTests
    {
        const float Kmh = 1f / 3.6f;

        /// <summary>The Portuguese classes that name a game class: local 50, arterial 50, rural 90/80, trunk 90/80, motorway 120/90.</summary>
        static RoadSpeedRules Portugal() => RoadSpeedRules.From(c => c switch
        {
            RoadClass.Local => (50, 50),
            RoadClass.Arterial => (50, 50),
            RoadClass.Rural => (90, 80),
            RoadClass.Trunk => (90, 80),
            RoadClass.Motorway => (120, 90),
            _ => null,
        });

        [Test]
        public void PresetsAtTheUsualLimitFollowTheClass()
        {
            RoadSpeedRules rules = RoadSpeedRules.From(c => c == RoadClass.Motorway ? (130, 90) : c == RoadClass.Local ? (40, 40) : null);
            Assert.That(rules.LimitFor(RoadClass.Motorway, 120f * Kmh), Is.EqualTo(130f / 3.6f));
            Assert.That(rules.LimitFor(RoadClass.Local, 50f * Kmh), Is.EqualTo(40f / 3.6f));
            Assert.That(rules.LimitFor(RoadClass.Collector, 50f * Kmh), Is.EqualTo(40f / 3.6f), "collectors no class names take the local street's");
        }

        [Test]
        public void SignedPresetsKeepTheirOwnLimit()
        {
            RoadSpeedRules rules = RoadSpeedRules.From(c => c == RoadClass.Local ? (40, 40) : c == RoadClass.Trunk ? (80, 70) : null);
            Assert.That(rules.LimitFor(RoadClass.Local, 30f * Kmh), Is.EqualTo(30f * Kmh), "a narrow street signed at 30");
            Assert.That(rules.LimitFor(RoadClass.Trunk, 100f * Kmh), Is.EqualTo(100f * Kmh), "an expressway signed at 100");
            Assert.That(rules.LimitFor(RoadClass.Rural, 90f * Kmh), Is.EqualTo(90f * Kmh), "no class covers rural roads");
            Assert.That(rules.LimitFor(RoadClass.Footway, 50f * Kmh), Is.EqualTo(50f * Kmh), "footways never follow a class");
        }

        [Test]
        public void HeavyVehiclesKeepToTheLowerLimit()
        {
            RoadSpeedRules pt = Portugal();
            Assert.That(pt.HeavyLimitKmh(RoadClass.Motorway), Is.EqualTo(90));
            Assert.That(pt.HeavyLimitFor(RoadClass.Motorway, 120f / 3.6f), Is.EqualTo(90f / 3.6f));
            Assert.That(pt.HeavyLimitFor(RoadClass.Rural, 90f / 3.6f), Is.EqualTo(80f / 3.6f));
            Assert.That(pt.HeavyLimitFor(RoadClass.Local, 50f / 3.6f), Is.EqualTo(0f), "no separate limit in town");
            Assert.That(pt.HeavyLimitFor(RoadClass.Motorway, 70f / 3.6f), Is.EqualTo(0f), "a bridge signed at 70 holds for everyone");
            Assert.That(pt.HeavyLimitFor(RoadClass.Collector, 50f / 3.6f), Is.EqualTo(0f));
        }

        [Test]
        public void UncoveredClassesKeepThePresets()
        {
            RoadSpeedRules pt = Portugal();
            Assert.That(pt.LimitKmh(RoadClass.Collector), Is.EqualTo(50));
            Assert.That(pt.LimitKmh(RoadClass.Footway), Is.EqualTo(0));

            RoadSpeedRules none = RoadSpeedRules.From(null);
            Assert.That(none.LimitFor(RoadClass.Motorway, 120f * Kmh), Is.EqualTo(120f * Kmh));
            Assert.That(none.HeavyLimitFor(RoadClass.Motorway, 120f * Kmh), Is.EqualTo(0f));
        }

        [Test]
        public void AHeavyLimitAboveTheLimitIsTheLimit()
        {
            RoadSpeedRules rules = RoadSpeedRules.From(c => c == RoadClass.Rural ? (80, 100) : null);
            Assert.That(rules.HeavyLimitKmh(RoadClass.Rural), Is.EqualTo(80));
            Assert.That(rules.HeavyLimitFor(RoadClass.Rural, 80f / 3.6f), Is.EqualTo(0f));
        }

        [Test]
        public void TheSameRulesGiveTheSameLimits()
        {
            float a = Portugal().LimitFor(RoadClass.Motorway, 120f * Kmh);
            float b = Portugal().LimitFor(RoadClass.Motorway, 120f * Kmh);
            Assert.That(System.BitConverter.SingleToInt32Bits(a), Is.EqualTo(System.BitConverter.SingleToInt32Bits(b)));
        }
    }
}
