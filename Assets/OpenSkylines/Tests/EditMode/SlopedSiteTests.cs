using System;
using NUnit.Framework;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>Buildings on sloping plots (SlopedSite, issue #262), Unity-free.</summary>
    public class SlopedSiteTests
    {
        // BuildingUse values (ZoneRules.cs is not in the Unity-free build).
        const int Housing = 0, Shops = 1, Industry = 3;

        // A 10 m wide, 12 m deep footprint. Heights: back left, back right, front right, front left, centre.
        static SlopeSurvey Ground(float bl, float br, float fr, float fl) =>
            new SlopeSurvey(bl, br, fr, fl, (bl + br + fr + fl) * 0.25f, 10f, 12f);

        [Test]
        public void LevelGroundNeedsNoBaseAndNoSteps()
        {
            SlopeSurvey flat = SlopeSurvey.Level(20f, 10f, 12f);
            float level = SlopedSite.GroundLevel(flat);
            Assert.That(level, Is.EqualTo(20f));
            Assert.That(flat.Slope, Is.EqualTo(0f));
            Assert.That(SlopedSite.BaseFor(flat, level), Is.EqualTo(SlopeBase.None));
            Assert.That(SlopedSite.EntranceSteps(flat, level, 5f), Is.EqualTo(0));
        }

        [Test]
        public void SlopeIsRiseOverRun()
        {
            // Falls 1.2 m over the 12 m depth towards the back: 10 %.
            SlopeSurvey s = Ground(19f, 19f, 20.2f, 20.2f);
            Assert.That(s.GradientAlong, Is.EqualTo(0.1f).Within(1e-4f));
            Assert.That(s.GradientAcross, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(s.Slope, Is.EqualTo(0.1f).Within(1e-4f));
        }

        [Test]
        public void TheEntranceMeetsTheStreetWhenTheGroundFallsAwayBehind()
        {
            // The street is at the top; the ground falls 4.8 m to the back (40 %, too steep for housing).
            SlopeSurvey steep = Ground(15.2f, 15.2f, 20f, 20f);
            Assert.That(SlopedSite.Fits(steep, SlopedSite.MaxSlope(Housing)), Is.False);

            // 3.6 m over 12 m: 30 %, fine for houses, not for shops or industry.
            SlopeSurvey s = Ground(16.4f, 16.4f, 20f, 20f);
            Assert.That(SlopedSite.Fits(s, SlopedSite.MaxSlope(Housing)), Is.True);
            Assert.That(SlopedSite.Fits(s, SlopedSite.MaxSlope(Shops)), Is.False);
            Assert.That(SlopedSite.Fits(s, SlopedSite.MaxSlope(Industry)), Is.False);

            float level = SlopedSite.GroundLevel(s);
            Assert.That(level, Is.EqualTo(20f), "the ground floor is level with the street");
            Assert.That(SlopedSite.EntranceSteps(s, level, 5f), Is.EqualTo(0), "no steps up from the pavement");
            Assert.That(SlopedSite.BaseFor(s, level), Is.EqualTo(SlopeBase.Stepped));
        }

        [Test]
        public void UphillTheBuildingDigsInAStoreyAtMostAndTheDoorGetsSteps()
        {
            // The street is at the bottom; the ground rises 4 m behind.
            SlopeSurvey s = Ground(24f, 24f, 20f, 20f);
            float level = SlopedSite.GroundLevel(s);
            Assert.That(level, Is.EqualTo(24f - SlopedSite.MaxCut).Within(1e-4f), "dug in by MaxCut, no more");
            int steps = SlopedSite.EntranceSteps(s, level, 10f);
            Assert.That(steps, Is.EqualTo((int)Math.Ceiling(1f / SlopedSite.Riser)));
            Assert.That(SlopedSite.EntranceSteps(s, level, 0.65f), Is.EqualTo(2), "only as many as fit in front");

            // A gentle rise: the door stays level with the street, the back is dug in.
            SlopeSurvey gentle = Ground(22f, 22f, 20f, 20f);
            Assert.That(SlopedSite.GroundLevel(gentle), Is.EqualTo(20f));
        }

        [Test]
        public void AStreetSlopingAlongTheFrontPutsTheFloorAtItsHigherEnd()
        {
            SlopeSurvey s = Ground(19f, 20f, 20f, 19f);
            float level = SlopedSite.GroundLevel(s);
            Assert.That(level, Is.EqualTo(20f));
            Assert.That(SlopedSite.BaseFor(s, level), Is.EqualTo(SlopeBase.Plinth));
            Assert.That(SlopedSite.EntranceSteps(s, level, 5f), Is.EqualTo(3), "half a metre up from the middle of the front");
        }

        [Test]
        public void ASteppedBaseFollowsTheFallInStrips()
        {
            SlopeSurvey s = Ground(14f, 14f, 20f, 20f);
            float level = SlopedSite.GroundLevel(s);
            Span<BaseStep> steps = stackalloc BaseStep[SlopedSite.MaxSteps];
            int n = SlopedSite.Steps(s, level, steps);
            Assert.That(n, Is.EqualTo(3));
            Assert.That(steps[0].AlongDepth, Is.True);
            Assert.That(steps[0].From, Is.EqualTo(0f));
            Assert.That(steps[n - 1].To, Is.EqualTo(1f));
            // The back strip goes down to the lowest ground, the front one hardly at all.
            Assert.That(steps[0].Bottom, Is.EqualTo(14f).Within(1e-4f));
            Assert.That(steps[n - 1].Bottom, Is.EqualTo(18f).Within(1e-4f));
            for (int k = 1; k < n; k++) Assert.That(steps[k].Bottom, Is.GreaterThan(steps[k - 1].Bottom));

            // 6 m under the back strip: two lower-ground storeys with windows; the front strip is only a plinth.
            Assert.That(SlopedSite.LowerFloors(steps[0], level), Is.EqualTo(2));
            Assert.That(SlopedSite.LowerFloors(steps[n - 1], level), Is.EqualTo(0));
        }

        [Test]
        public void AFallAcrossTheWidthStepsAcross()
        {
            SlopeSurvey s = Ground(20f, 16f, 16f, 20f);
            Span<BaseStep> steps = stackalloc BaseStep[SlopedSite.MaxSteps];
            int n = SlopedSite.Steps(s, SlopedSite.GroundLevel(s), steps);
            Assert.That(n, Is.GreaterThanOrEqualTo(2));
            Assert.That(steps[0].AlongDepth, Is.False);
            Assert.That(steps[n - 1].Bottom, Is.EqualTo(16f).Within(1e-4f), "the right side is the low side");
        }

        [Test]
        public void APlinthIsOneStrip()
        {
            SlopeSurvey s = Ground(19.4f, 19.4f, 20f, 20f);
            Span<BaseStep> steps = stackalloc BaseStep[SlopedSite.MaxSteps];
            Assert.That(SlopedSite.Steps(s, 20f, steps), Is.EqualTo(1));
            Assert.That(steps[0].Bottom, Is.EqualTo(19.4f).Within(1e-4f));
        }

        [Test]
        public void ThePadLevelsUnderTheFootprintWithBattersAndStaysInThePlot()
        {
            const float level = 20f;
            // Under the footprint: cut down to the floor, but no more than MaxCut; filled no more than MaxPadFill.
            Assert.That(SlopedSite.PadHeight(21.5f, level, 0f, true), Is.EqualTo(20f));
            Assert.That(SlopedSite.PadHeight(26f, level, 0f, true), Is.EqualTo(26f - SlopedSite.MaxCut));
            Assert.That(SlopedSite.PadHeight(17f, level, 0f, true), Is.EqualTo(17f + SlopedSite.MaxPadFill));
            // 3 m out, a 1:1.5 batter allows 2 m either way.
            Assert.That(SlopedSite.PadHeight(23f, level, 3f, true), Is.EqualTo(22f).Within(1e-4f));
            Assert.That(SlopedSite.PadHeight(21f, level, 3f, true), Is.EqualTo(21f));
            // Outside the plot nothing changes.
            Assert.That(SlopedSite.PadHeight(23f, level, 0f, false), Is.EqualTo(23f));
        }

        [Test]
        public void APadCutDeepIntoItsPlotIsLevelToTheWallAtItsEdge()
        {
            const float level = 20f;
            // Walled (#571): the cut is level across the plot instead of battered, still no deeper than MaxCut; the fill keeps its batters.
            Assert.That(SlopedSite.PadHeight(23f, level, 3f, true, true), Is.EqualTo(20f));
            Assert.That(SlopedSite.PadHeight(25f, level, 6f, true, true), Is.EqualTo(25f - SlopedSite.MaxCut));
            Assert.That(SlopedSite.PadHeight(17f, level, 3f, true, true), Is.EqualTo(SlopedSite.PadHeight(17f, level, 3f, true)));
            Assert.That(SlopedSite.PadHeight(23f, level, 3f, false, true), Is.EqualTo(23f), "outside the plot nothing changes");

            Assert.That(SlopedSite.WallsFor(SlopeSurvey.Level(20f, 10f, 10f), 20f), Is.False, "level ground needs no wall");
            var hill = new SlopeSurvey(22f, 22f, 20f, 20f, 21f, 10f, 10f);
            Assert.That(SlopedSite.WallsFor(hill, SlopedSite.GroundLevel(hill)), Is.True, "two metres up the hill behind the floor");
        }

        [Test]
        public void EarthworksAddDaysAndCostByTheGround()
        {
            Assert.That(SlopedSite.EarthworksDays(0), Is.EqualTo(0));
            Assert.That(SlopedSite.EarthworksDays(1), Is.EqualTo(1));
            Assert.That(SlopedSite.EarthworksDays(SlopedSite.EarthworksPerDay * 2 + 1), Is.EqualTo(3));
            Assert.That(SlopedSite.EarthworksDays(SlopedSite.EarthworksPerDay * 2, 20_000), Is.EqualTo(4), "rock digs at half the pace (issue #232)");
            double ordinary = SlopedSite.EarthworksCost(100, 50);
            Assert.That(ordinary, Is.EqualTo(150 * 12.0).Within(1e-6));
            Assert.That(SlopedSite.EarthworksCost(100, 50, 24_000), Is.GreaterThan(ordinary), "rock costs more to cut");
        }

        [Test]
        public void EveryUseHasAMaxSlope()
        {
            for (int use = 0; use <= 4; use++)
            {
                Assert.That(SlopedSite.MaxSlope(use), Is.GreaterThan(0f), use.ToString());
            }

            Assert.That(SlopedSite.MaxSlope(Industry), Is.LessThan(SlopedSite.MaxSlope(Housing)));
        }
    }
}
