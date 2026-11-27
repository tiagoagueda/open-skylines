using NUnit.Framework;
using OpenSkylines.Core.Rail;
using OpenSkylines.Core.Transit;

namespace OpenSkylines.Tests
{
    /// <summary>Moving-block signalling for metros (#205): braking-distance separation, and when a block may be shared.</summary>
    public class MovingBlockTests
    {
        static MovingBlock.Holder MetroAhead() => new MovingBlock.Holder { MovingBlock = true, Moving = true, AheadOnWay = true };

        [Test]
        public void OnlyMetroLinesRunOnMovingBlocks()
        {
            Assert.That(MovingBlock.Uses(TransitMode.Metro), Is.True);
            Assert.That(MovingBlock.Uses(TransitMode.CommuterRail), Is.False);
            Assert.That(MovingBlock.Uses(TransitMode.HeavyRail), Is.False);
            Assert.That(MovingBlock.Uses(TransitMode.Tram), Is.False);
        }

        [Test]
        public void TheGapIsTheBrakingDistancePlusTheMargin()
        {
            Assert.That(MovingBlock.BrakingDistance(0f, 1f), Is.Zero);
            Assert.That(MovingBlock.BrakingDistance(20f, 1f), Is.EqualTo(200f).Within(1e-3f));
            Assert.That(MovingBlock.SafeGap(20f, 1f), Is.EqualTo(200f + MovingBlock.MarginMetres).Within(1e-3f));
            Assert.That(MovingBlock.SafeGap(0f, 1f), Is.EqualTo(MovingBlock.MarginMetres), "standing, the margin alone");
            Assert.That(MovingBlock.SafeGap(20f, 1f), Is.GreaterThan(MovingBlock.SafeGap(10f, 1f)), "faster, further apart");
        }

        [Test]
        public void ClosingOnASlowerTrainWidensTheDesiredGap()
        {
            float level = MovingBlock.DesiredGap(15f, 15f, 1f, 1f);
            Assert.That(level, Is.EqualTo(MovingBlock.SafeGap(15f, 1f)).Within(1e-3f), "same speed: the safe gap");
            Assert.That(MovingBlock.DesiredGap(15f, 5f, 1f, 1f), Is.GreaterThan(level));
            Assert.That(MovingBlock.DesiredGap(15f, 25f, 1f, 1f), Is.GreaterThanOrEqualTo(MovingBlock.MarginMetres), "never under the margin");
        }

        [Test]
        public void MovingBlocksGiveShorterHeadways()
        {
            const float speed = 80f / 3.6f, decel = 0.9f, length = 120f;
            float moving = MovingBlock.HeadwaySeconds(speed, decel, length);
            float fixedBlocks = MovingBlock.FixedBlockHeadwaySeconds(speed, decel, length, 500f);
            Assert.That(moving, Is.EqualTo(20f).Within(0.5f));
            Assert.That(fixedBlocks, Is.EqualTo(40f).Within(0.5f));
            Assert.That(moving, Is.LessThan(fixedBlocks));
            Assert.That(MovingBlock.HeadwaySeconds(0f, decel, length), Is.EqualTo(float.PositiveInfinity));
        }

        [Test]
        public void AMetroTrainFollowsAnotherOnItsWayAhead()
        {
            Assert.That(MovingBlock.MayShare(true, MetroAhead()), Is.True);
        }

        [Test]
        public void TwoWayTrackAndSingleTrackAreHeldWhole()
        {
            Assert.That(MovingBlock.MayShare(false, MetroAhead()), Is.False);
        }

        [Test]
        public void ABlockAFixedBlockTrainHoldsIsHeldWhole()
        {
            MovingBlock.Holder h = MetroAhead();
            h.MovingBlock = false;
            Assert.That(MovingBlock.MayShare(true, h), Is.False, "mixed working: a train of another kind keeps its block");
        }

        [Test]
        public void ATrainStandingKeepsItsBlockAheadOfItsTail()
        {
            MovingBlock.Holder h = MetroAhead();
            h.Moving = false;
            Assert.That(MovingBlock.MayShare(true, h), Is.False, "at a platform: nobody runs through it");
            h.AskerStopsShort = true;
            Assert.That(MovingBlock.MayShare(true, h), Is.True, "a follower may come up behind it");
            h.AskerStopsShort = false;
            h.BehindAsker = true;
            Assert.That(MovingBlock.MayShare(true, h), Is.True, "a train waiting behind does not hold up the one ahead");
            h.MovingBlock = false;
            Assert.That(MovingBlock.MayShare(true, h), Is.False, "not behind a fixed-block train");
        }

        [Test]
        public void AFollowerWaitsTheMarginShortOfTheTail()
        {
            Assert.That(MovingBlock.WaitBehind(300f, 20f), Is.EqualTo(300f - MovingBlock.MarginMetres - 1f).Within(1e-3f));
            Assert.That(MovingBlock.WaitBehind(300f, -1f), Is.GreaterThan(0f), "coming from another lane");
            Assert.That(MovingBlock.WaitBehind(300f, 260f), Is.EqualTo(-1f), "already as close as it may come");
            Assert.That(MovingBlock.WaitBehind(30f, -1f), Is.EqualTo(-1f), "no room on the lane");
        }

        [Test]
        public void ATrainNotAheadOnTheWayIsNotFollowed()
        {
            MovingBlock.Holder h = MetroAhead();
            h.AheadOnWay = false;
            Assert.That(MovingBlock.MayShare(true, h), Is.False, "it could be coming up behind, or from another branch");
        }

        [Test]
        public void ATrainThatWillStandInTheBlockIsFollowedOnlyToShortOfIt()
        {
            MovingBlock.Holder h = MetroAhead();
            h.StopsInBlock = true;
            Assert.That(MovingBlock.MayShare(true, h), Is.False, "the follower would run into it standing");
            h.AskerStopsShort = true;
            Assert.That(MovingBlock.MayShare(true, h), Is.True);
        }
    }
}
