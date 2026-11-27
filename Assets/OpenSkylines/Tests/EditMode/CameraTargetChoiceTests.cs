using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>How the city's camera target sources choose "one near here" (issue #92).</summary>
    public class CameraTargetChoiceTests
    {
        [Test]
        public void NothingToChooseFromGivesNone()
        {
            Assert.That(CameraTargetChoice.Pick(new List<float>(), 3), Is.EqualTo(-1));
            Assert.That(CameraTargetChoice.Pick(null, 0), Is.EqualTo(-1));
        }

        [Test]
        public void TheFirstSeedTakesTheNearest()
        {
            var d = new List<float> { 900f, 4f, 100f, 25f };
            Assert.That(CameraTargetChoice.Pick(d, 0), Is.EqualTo(1));
        }

        [Test]
        public void SeedsGoRoundOnlyTheFewNearest()
        {
            var d = new List<float>();
            for (int i = 0; i < 50; i++) d.Add((50 - i) * (50 - i)); // index 49 nearest, 0 farthest

            var chosen = new HashSet<int>();
            for (uint seed = 0; seed < 100; seed++) chosen.Add(CameraTargetChoice.Pick(d, seed));

            Assert.That(chosen.Count, Is.EqualTo(CameraTargetChoice.Nearby));
            foreach (int i in chosen) Assert.That(i, Is.GreaterThanOrEqualTo(50 - CameraTargetChoice.Nearby));
            Assert.That(CameraTargetChoice.Pick(d, 1), Is.Not.EqualTo(CameraTargetChoice.Pick(d, 0)), "the next press moves to someone else");
        }

        [Test]
        public void FewerThanTheNearbyAllTakeTurnsAndTiesGoToTheLowerIndex()
        {
            var d = new List<float> { 9f, 9f, 1f };
            Assert.That(CameraTargetChoice.Pick(d, 0), Is.EqualTo(2));
            Assert.That(CameraTargetChoice.Pick(d, 1), Is.EqualTo(0));
            Assert.That(CameraTargetChoice.Pick(d, 2), Is.EqualTo(1));
            Assert.That(CameraTargetChoice.Pick(d, 3), Is.EqualTo(2));
        }
    }
}
