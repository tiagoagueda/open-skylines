using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Presentation.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>The fireworks of milestones and landmark openings (issue #782).</summary>
    public sealed class FireworksTests
    {
        const double Day = 1.0, Night = 0.0;

        [Test]
        public void AShowAskedForByDayWaitsForTheNightAndThenRunsItsCourse()
        {
            var nights = new FireworkNights();
            Assert.That(nights.AddAt(10f, 5f, 20f), Is.True);
            Assert.That(nights.Pass(1000f, Day), Is.False);
            Assert.That(nights.Showing, Is.False);

            Assert.That(nights.Pass(0.1f, Night), Is.True);
            Assert.That((nights.Current.X, nights.Current.Y, nights.Current.Z, nights.Elapsed), Is.EqualTo((10f, 5f, 20f, 0f)));
            Assert.That(nights.Pass(FireworkShow.Seconds - 1f, Day), Is.False, "begun, it goes on into the morning");
            Assert.That(nights.Showing, Is.True);
            nights.Pass(2f, Night);
            Assert.That(nights.Showing, Is.False);
            Assert.That(nights.Waiting, Is.EqualTo(0));
        }

        [Test]
        public void PlacesCloseTogetherShareAShowAndTheQueueIsShort()
        {
            var nights = new FireworkNights();
            Assert.That(nights.AddAt(0f, 0f, 0f), Is.True);
            Assert.That(nights.AddAt(FireworkNights.MergeWithin - 1f, 0f, 0f), Is.False);
            for (int i = 1; i < 10; i++) nights.AddAt(i * 1000f, 0f, 0f);
            Assert.That(nights.Waiting, Is.EqualTo(FireworkNights.MostWaiting));

            nights.Pass(0f, Night);
            Assert.That(nights.AddAt(10f, 0f, 10f), Is.False, "the show going on covers it");
        }

        [Test]
        public void AShowWithoutAPlaceIsOnlyOneAndAPlacedOneTakesItsTurn()
        {
            var nights = new FireworkNights();
            Assert.That(nights.AddAnywhere(), Is.True);
            Assert.That(nights.AddAnywhere(), Is.False);
            Assert.That(nights.AddAt(500f, 0f, 500f), Is.True);
            Assert.That(nights.Waiting, Is.EqualTo(1));
            Assert.That(nights.AddAnywhere(), Is.False);
            nights.Pass(0f, Night);
            Assert.That((nights.Current.HasPlace, nights.Current.X), Is.EqualTo((true, 500f)));

            var other = new FireworkNights();
            other.AddAnywhere();
            other.Pass(0f, Night);
            Assert.That(other.Current.HasPlace, Is.False);
            other.Place(1f, 2f, 3f);
            Assert.That((other.Current.HasPlace, other.Current.Z), Is.EqualTo((true, 3f)));
        }

        [Test]
        public void RocketsClimbAndBurstAboveTheGroundTheSameEveryTime()
        {
            int most = 0;
            for (float t = 0f; t <= FireworkShow.Seconds; t += 0.25f)
            {
                var glows = new List<FireworkGlow>();
                FireworkShow.Rockets(t, 3, glows);
                most = System.Math.Max(most, glows.Count);
                Assert.That(glows.All(g => g.Size >= 0f && g.Y >= 0f && g.Colour >= 0 && g.Colour < FireworkShow.Colours), Is.True, "at " + t);
                var again = new List<FireworkGlow>();
                FireworkShow.Rockets(t, 3, again);
                Assert.That(again.Select(g => (g.X, g.Y, g.Z, g.Size)), Is.EqualTo(glows.Select(g => (g.X, g.Y, g.Z, g.Size))));
            }

            Assert.That(most, Is.GreaterThan(FireworkShow.SparksPerRocket));
            var after = new List<FireworkGlow>();
            FireworkShow.Rockets(FireworkShow.Seconds, 3, after);
            Assert.That(after.Count, Is.EqualTo(0), "all burnt out by the end");
        }

        [Test]
        public void ReducedMotionLightsStayStillAndFadeGently()
        {
            var early = new List<FireworkGlow>();
            var later = new List<FireworkGlow>();
            FireworkShow.Lights(1f, 2, early);
            FireworkShow.Lights(10f, 2, later);
            Assert.That(early.Count, Is.EqualTo(FireworkShow.LightCount));
            Assert.That(early.Select(g => (g.X, g.Y, g.Z, g.Colour)), Is.EqualTo(later.Select(g => (g.X, g.Y, g.Z, g.Colour))), "nothing moves or changes colour");
            Assert.That(early[0].Size, Is.LessThan(later[0].Size));
            var end = new List<FireworkGlow>();
            FireworkShow.Lights(FireworkShow.Seconds, 2, end);
            Assert.That(end.Count, Is.EqualTo(0));
        }
    }
}
