using NUnit.Framework;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Tests
{
    /// <summary>What the lane editor (issue #159) offers for each strip. Plain .NET.</summary>
    public class LaneStripChoicesTests
    {
        [Test]
        public void ThePaletteLeavesOutRoadworksAndRailwayTrack()
        {
            Assert.That(LaneStripChoices.Palette, Has.Member(LaneType.Driving));
            Assert.That(LaneStripChoices.Palette, Has.Member(LaneType.Sidewalk));
            Assert.That(LaneStripChoices.Palette, Has.No.Member(LaneType.Construction));
            Assert.That(LaneStripChoices.Palette, Has.No.Member(LaneType.Rail));
            Assert.That(LaneStripChoices.Offered(LaneType.Bus), Is.True);
            Assert.That(LaneStripChoices.Offered(LaneType.Rail), Is.False);
        }

        [Test]
        public void EveryTypeHasAPictogramANameAndOffersItsUsualSurface()
        {
            foreach (LaneType type in System.Enum.GetValues(typeof(LaneType)))
            {
                Assert.That(LaneStripChoices.Icon(type), Is.Not.Empty, type.ToString());
                Assert.That(LaneStripChoices.Name(type), Is.Not.Empty, type.ToString());
                Assert.That(LaneStripChoices.Surfaces(type), Has.Member(type.DefaultSurface()), type.ToString());
            }
        }

        [Test]
        public void VehicleLanesAreNeverOfferedGrass()
        {
            foreach (LaneType type in new[] { LaneType.Driving, LaneType.Bus, LaneType.Biking, LaneType.Parking, LaneType.SharedLeftTurn })
            {
                foreach (Surface surface in LaneStripChoices.Surfaces(type))
                {
                    Assert.That(SurfaceInfo.Of(surface).Drivable, Is.True, $"{type} {surface}");
                }
            }
        }

        [Test]
        public void DirectedStripsRunOneWayAndTheRestBothWays()
        {
            Assert.That(LaneStripChoices.Directions(LaneType.Driving), Is.EqualTo(new[] { LaneDirection.Forward, LaneDirection.Backward }));
            Assert.That(LaneStripChoices.Directions(LaneType.Parking), Is.EqualTo(new[] { LaneDirection.Forward, LaneDirection.Backward }));
            Assert.That(LaneStripChoices.Directions(LaneType.Sidewalk), Is.EqualTo(new[] { LaneDirection.Both }));
            Assert.That(LaneStripChoices.Directions(LaneType.Median), Is.EqualTo(new[] { LaneDirection.Both }));
            Assert.That(LaneStripChoices.Directions(LaneType.Rail), Has.Member(LaneDirection.Both));
            Assert.That(LaneStripChoices.HasTurns(LaneType.Driving), Is.True);
            Assert.That(LaneStripChoices.HasTurns(LaneType.Parking), Is.False);
            Assert.That(LaneStripChoices.HasTurns(LaneType.Sidewalk), Is.False);
        }

        [Test]
        public void WidthStepsSnapToTheGridAndStayInBounds()
        {
            Assert.That(LaneStripChoices.StepWidth(LaneType.Driving, 3.5f, true), Is.EqualTo(3.75f).Within(1e-4f));
            Assert.That(LaneStripChoices.StepWidth(LaneType.Driving, 3.5f, false), Is.EqualTo(3.25f).Within(1e-4f));
            Assert.That(LaneStripChoices.StepWidth(LaneType.Driving, 3.3f, true), Is.EqualTo(3.5f).Within(1e-4f));
            Assert.That(LaneStripChoices.StepWidth(LaneType.Driving, 3.3f, false), Is.EqualTo(3.25f).Within(1e-4f));
            Assert.That(LaneStripChoices.StepWidth(LaneType.Driving, 2.75f, false), Is.EqualTo(LaneType.Driving.MinWidth()));
            float max = LaneStripChoices.MaxWidth(LaneType.Buffer);
            Assert.That(LaneStripChoices.StepWidth(LaneType.Buffer, max, true), Is.EqualTo(max).Within(1e-4f));
        }

        [Test]
        public void TurnMarkingsAndDirectionsHaveGameIcons()
        {
            foreach (TurnMask turn in LaneStripChoices.Turns)
            {
                Assert.That(LaneStripChoices.TurnIcon(turn), Does.StartWith("os-turn-"), turn.ToString());
            }

            Assert.That(LaneStripChoices.DirectionIcon(LaneDirection.Forward), Is.EqualTo("os-lane-forward"));
        }

        [Test]
        public void StripWidthsShowCentimetres()
        {
            Assert.That(DisplayUnits.StripWidth(3.25, UnitSystem.Metric), Does.Contain("3").And.Contain("25"));
            Assert.That(DisplayUnits.StripWidth(3.5, UnitSystem.Imperial), Does.Contain("11.5"));
        }
    }
}
