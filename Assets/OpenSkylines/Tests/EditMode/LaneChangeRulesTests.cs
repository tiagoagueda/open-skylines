using NUnit.Framework;
using OpenSkylines.Core.Traffic;

namespace OpenSkylines.Tests
{
    /// <summary>The arithmetic of lane changes: IDM, gap acceptance and MOBIL's incentive (#141).</summary>
    public class LaneChangeRulesTests
    {
        // A car: 1.5 m/s² up, 2.5 down, 2 m stopped gap, 1.2 s headway.
        static float Car(float v, float v0, float gap, float leaderSpeed) =>
            LaneChangeRules.Idm(v, v0, gap, leaderSpeed, 1.5f, 2.5f, 2f, 1.2f);

        [Test]
        public void IdmSetsOffFreelyAndHoldsItsSpeed()
        {
            Assert.That(Car(0f, 16f, float.PositiveInfinity, 0f), Is.EqualTo(1.5f).Within(1e-4f));
            Assert.That(Car(16f, 16f, float.PositiveInfinity, 0f), Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void IdmBrakesHardCloseBehindAStoppedVehicle()
        {
            Assert.That(Car(14f, 16f, 10f, 0f), Is.EqualTo(-9f), "capped at an emergency stop");
            Assert.That(Car(10f, 16f, 60f, 10f), Is.GreaterThan(-1f), "a long gap behind one at the same speed is easy");
        }

        [Test]
        public void UrgencyGrowsTowardsTheLine()
        {
            Assert.That(LaneChangeRules.Urgency(LaneChangeRules.MandatoryLookahead + 10f), Is.EqualTo(0f));
            Assert.That(LaneChangeRules.Urgency(0f), Is.EqualTo(1f));
            Assert.That(LaneChangeRules.SafeDecel(0f), Is.EqualTo(LaneChangeRules.ComfortDecel));
            Assert.That(LaneChangeRules.SafeDecel(1f), Is.EqualTo(LaneChangeRules.UrgentDecel));
            Assert.That(LaneChangeRules.MinSideGap(2f, 0f), Is.EqualTo(2f));
            Assert.That(LaneChangeRules.MinSideGap(2f, 1f), Is.EqualTo(0.5f));
        }

        [Test]
        public void GapsAreAcceptedOnlyWithRoomAndSafeBraking()
        {
            float safe = LaneChangeRules.SafeDecel(0f);
            Assert.That(LaneChangeRules.Accepts(30f, 2f, 30f, 2f, 0.5f, -0.5f, safe), Is.True);
            Assert.That(LaneChangeRules.Accepts(1f, 2f, 30f, 2f, 0.5f, -0.5f, safe), Is.False, "no room ahead");
            Assert.That(LaneChangeRules.Accepts(30f, 2f, 1f, 2f, 0.5f, -0.5f, safe), Is.False, "no room behind");
            Assert.That(LaneChangeRules.Accepts(30f, 2f, 30f, 2f, 0.5f, -3f, safe), Is.False, "the follower would brake too hard");

            // The same tight gap that is refused at leisure is taken at the line.
            float followerBrakes = Car(8f, 16f, 6f, 8f);
            Assert.That(LaneChangeRules.Accepts(30f, LaneChangeRules.MinSideGap(2f, 0f), 6f, LaneChangeRules.MinSideGap(2f, 0f), 0f,
                followerBrakes, LaneChangeRules.SafeDecel(0f)), Is.False);
            Assert.That(LaneChangeRules.Accepts(30f, LaneChangeRules.MinSideGap(2f, 1f), 6f, LaneChangeRules.MinSideGap(2f, 1f), 0f,
                followerBrakes, LaneChangeRules.SafeDecel(1f)), Is.True);
        }

        [Test]
        public void PassingASlowVehicleIsWorthItAndKeepingToTheNearSideIsCheap()
        {
            // Stuck at 6 m/s behind a lorry, an empty lane beside.
            float now = Car(6f, 16f, 10f, 6f);
            float after = Car(6f, 16f, float.PositiveInfinity, 0f);
            float incentive = LaneChangeRules.Incentive(after, now, 0f, 0f, 0f, 0f);
            Assert.That(incentive, Is.GreaterThan(LaneChangeRules.Needed(towardsNearSide: false) + LaneChangeRules.RouteBias));

            // On an empty road nothing is gained: moving out is refused, moving back in is taken.
            Assert.That(0f, Is.LessThan(LaneChangeRules.Needed(towardsNearSide: false)));
            Assert.That(0f, Is.GreaterThan(LaneChangeRules.Needed(towardsNearSide: true)));

            // Cutting in hard in front of someone costs the changer its incentive.
            float cut = LaneChangeRules.Incentive(0.2f, 0f, -3f, 0f, 0f, 0f);
            Assert.That(cut, Is.LessThan(LaneChangeRules.Needed(towardsNearSide: true)));
        }
    }
}
