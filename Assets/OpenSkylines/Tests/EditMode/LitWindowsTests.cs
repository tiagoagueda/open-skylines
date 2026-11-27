using NUnit.Framework;
using OpenSkylines.Core.Assets;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Lit windows at night (<see cref="LitWindows"/>): which glass lights
    /// up, by building type; the same windows stay lit as the share grows; the
    /// share matches on average; seeds are stable; shop signs shine only after
    /// dark while shops are open.
    /// </summary>
    public sealed class LitWindowsTests
    {
        [Test]
        public void BuildingsKeepTheirUsesHoursAndPropsNeverLightUp()
        {
            Assert.That(LitWindows.UseOf(BuildingType.Residential), Is.EqualTo(WindowUse.Home));
            Assert.That(LitWindows.UseOf(BuildingType.Office), Is.EqualTo(WindowUse.Office));
            Assert.That(LitWindows.UseOf(BuildingType.Commercial), Is.EqualTo(WindowUse.Shop));
            Assert.That(LitWindows.UseOf(BuildingType.Industrial), Is.EqualTo(WindowUse.Industry));
            Assert.That(LitWindows.UseOf(BuildingType.Prop), Is.EqualTo(WindowUse.None));
            Assert.That(LitWindows.UseOf(BuildingType.Vehicle), Is.EqualTo(WindowUse.None));
        }

        [Test]
        public void WindowAndSignMaterialsAreKnownByName()
        {
            Assert.That(LitWindows.IsWindowMaterial("window"), Is.True);
            Assert.That(LitWindows.IsWindowMaterial("glass"), Is.True);
            Assert.That(LitWindows.IsWindowMaterial("glass_tinted"), Is.True);
            Assert.That(LitWindows.IsWindowMaterial("glassfibre"), Is.False);
            Assert.That(LitWindows.IsWindowMaterial("light_warm"), Is.False);
            Assert.That(LitWindows.IsWindowMaterial(null), Is.False);
            Assert.That(LitWindows.IsSignMaterial("fascia_red"), Is.True);
            // Road markings and railway signs are not shop signs.
            Assert.That(LitWindows.IsSignMaterial("sign_white"), Is.False);
        }

        [Test]
        public void WindowSeedsAreStableAndDifferBetweenWindows()
        {
            int a = LitWindows.WindowSeed(1.3f, 4.2f, 6.06f);
            Assert.That(LitWindows.WindowSeed(1.3f, 4.2f, 6.06f), Is.EqualTo(a));
            Assert.That(a, Is.InRange(1, LitWindows.SeedMask + 1));
            int distinct = 0;
            for (int i = 0; i < 20; i++)
            {
                if (LitWindows.WindowSeed(-6f + 2.6f * i, 4.2f, 6.06f) != a) distinct++;
            }

            Assert.That(distinct, Is.GreaterThanOrEqualTo(19));
            Assert.That(LitWindows.BuildingSeed(120.5f, -33.2f), Is.EqualTo(LitWindows.BuildingSeed(120.5f, -33.2f)));
            Assert.That(LitWindows.BuildingSeed(120.5f, -33.2f), Is.LessThan(1u << 24), "24 bits, exact in a float");
        }

        [Test]
        public void TheSameWindowsStayLitAsTheShareGrows()
        {
            uint building = LitWindows.BuildingSeed(250f, 80f);
            for (int w = 1; w <= 2000; w += 7)
            {
                bool before = false;
                for (float share = 0f; share <= 1f; share += 0.05f)
                {
                    bool now = LitWindows.IsLit(w, building, share);
                    Assert.That(!before || now, Is.True, $"window {w} went dark as the share rose to {share}");
                    before = now;
                }

                Assert.That(LitWindows.IsLit(w, building, 0f), Is.False);
            }
        }

        [Test]
        public void TheLitShareHoldsOnAverage()
        {
            uint building = LitWindows.BuildingSeed(-40f, 12f);
            int lit = 0;
            const int n = 4000;
            for (int w = 1; w <= n; w++)
            {
                if (LitWindows.IsLit(w, building, 0.3f)) lit++;
            }

            Assert.That(lit / (float)n, Is.EqualTo(0.3f).Within(0.04f));
        }

        [Test]
        public void BuildingsVaryAndEmptyOnesStayDark()
        {
            float lo = 1f, hi = 0f;
            for (int i = 0; i < 200; i++)
            {
                float s = LitWindows.BuildingShare(0.5f, LitWindows.BuildingSeed(i * 13.7f, i * 3.1f));
                lo = System.Math.Min(lo, s);
                hi = System.Math.Max(hi, s);
                Assert.That(s, Is.InRange(0.35f, 0.65f));
            }

            Assert.That(hi - lo, Is.GreaterThan(0.15f), "some buildings keep later hours than others");
            Assert.That(LitWindows.BuildingShare(0.9f, 12345u, occupancy: 0f), Is.EqualTo(0f));
            Assert.That(LitWindows.BuildingShare(0.4f, 12345u, occupancy: 0.5f),
                Is.EqualTo(LitWindows.BuildingShare(0.4f, 12345u) * 0.5f).Within(1e-5f));
        }

        [Test]
        public void SignsShineAfterDarkWhileShopsAreOpen()
        {
            Assert.That(LitWindows.SignGlow(0.95f, 1f), Is.EqualTo(1f));
            Assert.That(LitWindows.SignGlow(0.95f, 0f), Is.EqualTo(0f), "not by day");
            Assert.That(LitWindows.SignGlow(0.10f, 1f), Is.EqualTo(0f), "not while shut");
            Assert.That(LitWindows.GlowFor(0f), Is.EqualTo(0f));
            Assert.That(LitWindows.GlowFor(1f), Is.EqualTo(1f));
            Assert.That(LitWindows.GlowFor(0.5f), Is.InRange(0.01f, 0.99f));
        }
    }
}
