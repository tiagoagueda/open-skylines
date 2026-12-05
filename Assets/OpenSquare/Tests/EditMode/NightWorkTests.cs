using NUnit.Framework;
using OpenSquare.Presentation.Sky;

namespace OpenSquare.Tests
{
    /// <summary>Building at night: the ambient lift and the cursor spotlight (issue #596).</summary>
    public sealed class NightWorkTests
    {
        [Test]
        public void ALiftedNightIsAboutDuskAndTheDayIsLeftAlone()
        {
            Assert.That(NightWork.ShownDaylight(0f, 0f), Is.EqualTo(0f), "no tool: the real night");
            Assert.That(NightWork.ShownDaylight(0f, 1f), Is.EqualTo(NightWork.LiftedDaylight));
            Assert.That(NightWork.ShownDaylight(0f, 0.5f), Is.EqualTo(NightWork.LiftedDaylight / 2f).Within(1e-6f));
            Assert.That(NightWork.ShownDaylight(0.8f, 1f), Is.EqualTo(0.8f), "daylight is never lowered");
            Assert.That(NightWork.ShownDaylight(0.2f, 1f), Is.EqualTo(NightWork.LiftedDaylight).Within(1e-6f));

            Assert.That(NightWork.ShownMoonlight(0.02f, 0f), Is.EqualTo(0.02f), "no tool: the real moonlight");
            Assert.That(NightWork.ShownMoonlight(0.02f, 1f), Is.EqualTo(NightWork.LiftedMoonlight).Within(1e-6f), "a moonless night is lifted");
            Assert.That(NightWork.ShownMoonlight(1.25f, 1f), Is.EqualTo(1.25f), "the sun is never dimmed");
        }

        [Test]
        public void TheLiftComesInAndGoesOverAMoment()
        {
            float lift = 0f;
            lift = NightWork.NextLift(lift, true, 0.1f);
            Assert.That(lift, Is.GreaterThan(0f).And.LessThan(0.5f), "eased, not at once");
            for (int i = 0; i < 120; i++) lift = NightWork.NextLift(lift, true, 1f / 30f);
            Assert.That(lift, Is.EqualTo(1f), "settles on full");
            lift = NightWork.NextLift(lift, false, 5f);
            Assert.That(lift, Is.EqualTo(0f), "and back to none");
            Assert.That(NightWork.NextLift(0.5f, true, 0f), Is.EqualTo(0.5f), "a paused frame changes nothing");
        }

        [Test]
        public void TheSpotlightIs100To200MetresAcrossAndOnlyAtNightWithAToolOn()
        {
            Assert.That(NightWork.SpotRadius(20f) * 2f, Is.EqualTo(100f));
            Assert.That(NightWork.SpotRadius(300f) * 2f, Is.EqualTo(150f));
            Assert.That(NightWork.SpotRadius(4000f) * 2f, Is.EqualTo(200f));

            Assert.That(NightWork.ShowsSpotlight(true, true, 1f), Is.True);
            Assert.That(NightWork.ShowsSpotlight(false, true, 1f), Is.False, "the setting is off");
            Assert.That(NightWork.ShowsSpotlight(true, false, 1f), Is.False, "no tool in hand");
            Assert.That(NightWork.ShowsSpotlight(true, true, 0f), Is.False, "by day");
        }

        [Test]
        public void LiftStrengthIsASettingClampedToItsRange()
        {
            try
            {
                Assert.That(NightWork.LiftStrength, Is.EqualTo(NightWork.DefaultLift));
                NightWork.LiftStrength = 0f;
                Assert.That(NightWork.ShownMoonlight(0.02f, 1f), Is.EqualTo(0.02f), "off: the real night");
                NightWork.LiftStrength = 5f;
                Assert.That(NightWork.LiftStrength, Is.EqualTo(NightWork.MaxLift));
                NightWork.LiftStrength = -1f;
                Assert.That(NightWork.LiftStrength, Is.EqualTo(0f));
            }
            finally
            {
                NightWork.LiftStrength = NightWork.DefaultLift;
            }
        }
    }
}
