using NUnit.Framework;
using OpenSkylines.Core.Roads.Bridges;

namespace OpenSkylines.Tests
{
    /// <summary>Junctions and ramps on viaducts (#164): the rules shared by the road editor and the bridge drawing. Unity-free.</summary>
    public class ViaductRampsTests
    {
        static BridgeRules Rules => BridgeRules.Default();

        [Test]
        public void ARoadIsInTheAirFromTheViaductHeight()
        {
            Assert.That(ViaductRamps.Aloft(26f, 20f, Rules), Is.True, "6 m up");
            Assert.That(ViaductRamps.Aloft(25f, 20f, Rules), Is.False, "5 m up: an embankment");
            BridgeRules high = BridgeRules.Default();
            high.ViaductFrom = 10f;
            Assert.That(ViaductRamps.Aloft(26f, 20f, high), Is.False, "a ruleset may raise it");
        }

        [Test]
        public void ARoadLeavingARoadInTheAirIsElevated()
        {
            Assert.That(ViaductRamps.MustElevate(elevates: false, startAloft: true, endAloft: false), Is.True);
            Assert.That(ViaductRamps.MustElevate(elevates: false, startAloft: false, endAloft: true), Is.True);
            Assert.That(ViaductRamps.MustElevate(elevates: false, startAloft: false, endAloft: false), Is.False, "on the ground it keeps its mode");
            Assert.That(ViaductRamps.MustElevate(elevates: true, startAloft: true, endAloft: true), Is.False, "already elevated");
        }

        [Test]
        public void OnlyAnElevatedRoadLevelWithAViaductJoinsIt()
        {
            Assert.That(ViaductRamps.JoinsAtHeight(elevates: true, over: 0.4f, tolerance: 1.5f), Is.True);
            Assert.That(ViaductRamps.JoinsAtHeight(elevates: true, over: -1.5f, tolerance: 1.5f), Is.True);
            Assert.That(ViaductRamps.JoinsAtHeight(elevates: true, over: 3f, tolerance: 1.5f), Is.False, "too far above to join");
            Assert.That(ViaductRamps.JoinsAtHeight(elevates: false, over: 0f, tolerance: 1.5f), Is.False, "a road on the ground does not");
        }

        [Test]
        public void ARampIsItsRiseOverTheGradeLong()
        {
            Assert.That(ViaductRamps.LeastLength(15f, 0.06f), Is.EqualTo(250f).Within(1e-3f));
            Assert.That(ViaductRamps.LeastLength(-15f, 0.06f), Is.EqualTo(250f).Within(1e-3f), "down as up");
            Assert.That(float.IsPositiveInfinity(ViaductRamps.LeastLength(1f, 0f)), Is.True);
        }
    }
}
