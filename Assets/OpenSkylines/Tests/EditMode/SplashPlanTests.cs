using System.Collections.Generic;
using NUnit.Framework;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>The splash screen's timing (issue #830).</summary>
    public class SplashPlanTests
    {
        [Test]
        public void ThePlayerShowsItButAutomatedRunsDoNot()
        {
            Assert.That(SplashPlan.ShouldShow(new[] { "OpenSkylines.exe" }, false), Is.True);
            Assert.That(SplashPlan.ShouldShow(new[] { "OpenSkylines.exe", "-screen-width", "1600", "-logFile", "a.log" }, false), Is.True,
                "Unity's own switches do not count");
            Assert.That(SplashPlan.ShouldShow(new[] { "OpenSkylines.exe" }, true), Is.False, "batch mode");
            Assert.That(SplashPlan.ShouldShow(new[] { "OpenSkylines.exe", "-osjoin", "127.0.0.1:47625" }, false), Is.False);
            Assert.That(SplashPlan.ShouldShow(new[] { "OpenSkylines.exe", "-osuishot", "menu.png" }, false), Is.False);
            Assert.That(SplashPlan.ShouldShow(new[] { "OpenSkylines.exe", SplashPlan.ShotSwitch, "splash.png" }, false), Is.True);
        }

        [Test]
        public void TheCityStartsEmptyAndIsFinishedBeforeTheEnd()
        {
            Assert.That(SplashPlan.Road(0f), Is.EqualTo(0f));
            Assert.That(SplashPlan.Title(0f), Is.EqualTo(0f));
            Assert.That(SplashPlan.Lights(0f), Is.EqualTo(0f));
            float end = SplashPlan.Seconds - SplashPlan.FadeSeconds;
            Assert.That(SplashPlan.Road(end), Is.EqualTo(1f));
            Assert.That(SplashPlan.Title(end), Is.EqualTo(1f));
            Assert.That(SplashPlan.Lights(end), Is.EqualTo(1f));
            Assert.That(SplashPlan.CranePlot(end), Is.EqualTo(-1), "the crane has gone");
            for (int plot = 0; plot < SplashPlan.Buildings; plot++)
            {
                Assert.That(SplashPlan.Building(plot, 0f), Is.EqualTo(0f), "plot " + plot);
                Assert.That(SplashPlan.Building(plot, end), Is.EqualTo(1f), "plot " + plot);
            }
        }

        [Test]
        public void BuildingsOnlyRiseAndTheCraneGoesToOneUnderConstruction()
        {
            var before = new float[SplashPlan.Buildings];
            var craned = new HashSet<int>();
            for (float t = 0f; t <= SplashPlan.Seconds; t += 0.05f)
            {
                for (int plot = 0; plot < SplashPlan.Buildings; plot++)
                {
                    float height = SplashPlan.Building(plot, t);
                    Assert.That(height, Is.GreaterThanOrEqualTo(before[plot]));
                    before[plot] = height;
                }

                int crane = SplashPlan.CranePlot(t);
                if (crane < 0) continue;
                craned.Add(crane);
                Assert.That(SplashPlan.Building(crane, t), Is.LessThan(1f));
            }

            Assert.That(craned.Count, Is.EqualTo(SplashPlan.Buildings), "every plot gets the crane in turn");
        }

        [Test]
        public void ReducedMotionShowsTheFinishedCityForLessTime()
        {
            Assert.That(SplashPlan.Length(true), Is.LessThan(SplashPlan.Length(false)));
            float t = SplashPlan.SceneTime(0f, true);
            Assert.That(SplashPlan.Road(t), Is.EqualTo(1f));
            Assert.That(SplashPlan.Lights(t), Is.EqualTo(1f));
            Assert.That(SplashPlan.SceneTime(1.25f, false), Is.EqualTo(1.25f));
        }

        [Test]
        public void NoStatusLineRepeatsWhileItLastsWhateverTheSeed()
        {
            foreach (int seed in new[] { 0, 7, -1, int.MinValue, int.MaxValue })
            {
                var seen = new HashSet<string>();
                int lines = (int)(SplashPlan.Seconds / SplashPlan.LineSeconds);
                Assert.That(lines, Is.LessThanOrEqualTo(SplashPlan.LineCount));
                for (int i = 0; i < lines; i++)
                {
                    Assert.That(seen.Add(SplashPlan.Line(i * SplashPlan.LineSeconds + 0.1f, seed)), Is.True, "seed " + seed);
                }
            }
        }
    }
}
