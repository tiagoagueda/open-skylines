using NUnit.Framework;
using OpenSkylines.Presentation.Audio;

namespace OpenSkylines.Tests
{
    public sealed class ThunderRulesTests
    {
        [Test]
        public void ThunderComesLaterFromFurtherOff()
        {
            Assert.That(ThunderRules.DelaySeconds(343f), Is.EqualTo(1f).Within(1e-4f));
            Assert.That(ThunderRules.DelaySeconds(3430f), Is.EqualTo(10f).Within(1e-3f));
        }

        [Test]
        public void FarThunderIsQuieterAndDeeper()
        {
            Assert.That(ThunderRules.Volume(300f), Is.EqualTo(1f));
            Assert.That(ThunderRules.Volume(20_000f), Is.EqualTo(ThunderRules.FarVolume).Within(1e-5f));
            Assert.That(ThunderRules.Volume(1000f), Is.GreaterThan(ThunderRules.Volume(4000f)));
            Assert.That(ThunderRules.Pitch(1000f), Is.GreaterThan(ThunderRules.Pitch(4000f)));
        }

        [Test]
        public void ThunderComesFromTheSideOfTheFlash()
        {
            // Looking north, a flash to the east is on the right; looking south, on the left.
            Assert.That(ThunderRules.Pan(1000f, 0f, 0f), Is.EqualTo(0.8f).Within(1e-4f));
            Assert.That(ThunderRules.Pan(1000f, 0f, 180f), Is.EqualTo(-0.8f).Within(1e-4f));
            Assert.That(ThunderRules.Pan(1000f, 0f, 90f), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(ThunderRules.Pan(0f, 0f, 45f), Is.EqualTo(0f));
        }

        [Test]
        public void AClapIsHeardWhenItsSoundArrivesAndOnlyOnce()
        {
            var queue = new ThunderQueue();
            Assert.That(queue.Flash(10f, 3430f, 0f, 3430f, 0f), Is.True);
            Assert.That(queue.TryTake(19.9f, out _), Is.False);
            Assert.That(queue.TryTake(20.1f, out ThunderClap clap), Is.True);
            Assert.That(clap.Due, Is.EqualTo(20f).Within(1e-3f));
            Assert.That(queue.TryTake(30f, out _), Is.False);
        }

        [Test]
        public void ANearLaterStrikeIsHeardBeforeAFarEarlierOne()
        {
            var queue = new ThunderQueue();
            queue.Flash(0f, 6000f, 0f, 6000f, 0f);
            queue.Flash(1f, 343f, 0f, 343f, 0f);
            Assert.That(queue.TryTake(100f, out ThunderClap first), Is.True);
            Assert.That(first.Due, Is.EqualTo(2f).Within(1e-3f));
            Assert.That(queue.TryTake(100f, out ThunderClap second), Is.True);
            Assert.That(second.Due, Is.GreaterThan(first.Due));
        }

        [Test]
        public void ClapsOnTopOfEachOtherMerge()
        {
            var queue = new ThunderQueue();
            Assert.That(queue.Flash(0f, 3430f, 0f, 3430f, 0f), Is.True);
            Assert.That(queue.Flash(0.5f, 3430f, 0f, 3430f, 0f), Is.False);
            Assert.That(queue.TryTake(10f, out _), Is.True);
            Assert.That(queue.Flash(10f, 343f, 0f, 343f, 0f), Is.False, "just after the clap heard");
            Assert.That(queue.Flash(13f, 343f, 0f, 343f, 0f), Is.True);
            queue.Clear();
            Assert.That(queue.Count, Is.EqualTo(0));
        }
    }
}
