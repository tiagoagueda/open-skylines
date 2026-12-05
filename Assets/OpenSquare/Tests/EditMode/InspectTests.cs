using NUnit.Framework;
using OpenSquare.Core.Utilities;
using OpenSquare.Core.Zoning;
using OpenSquare.UI;

namespace OpenSquare.Tests
{
    /// <summary>Click-to-inspect: picking a building with a ray, and what the building panel says about it.</summary>
    public class InspectTests
    {
        // A 10 m by 20 m building, 12 m tall, centred on (100, 50), facing +Z.
        static float Hit(float ox, float oy, float oz, float dx, float dy, float dz, float fx = 0f, float fz = 1f) =>
            InspectMaths.RayBox(ox, oy, oz, dx, dy, dz, 100f, 50f, fx, fz, 5f, 10f, 0f, 12f);

        [Test]
        public void StraightDownOntoTheRoofHitsAtTheRoof()
        {
            Assert.That(Hit(100f, 100f, 50f, 0f, -1f, 0f), Is.EqualTo(88f).Within(1e-4f));
        }

        [Test]
        public void TheWallFacingTheCameraIsWhereTheRayEnters()
        {
            // Level at 6 m, coming from the west: the west wall is at x = 95.
            Assert.That(Hit(0f, 6f, 50f, 1f, 0f, 0f), Is.EqualTo(95f).Within(1e-4f));
        }

        [Test]
        public void ARayPastTheBuildingMisses()
        {
            Assert.That(Hit(0f, 6f, 70f, 1f, 0f, 0f), Is.EqualTo(InspectMaths.Miss));
            Assert.That(Hit(0f, 20f, 50f, 1f, 0f, 0f), Is.EqualTo(InspectMaths.Miss), "over the roof");
            Assert.That(Hit(200f, 6f, 50f, 1f, 0f, 0f), Is.EqualTo(InspectMaths.Miss), "pointing away");
        }

        [Test]
        public void ATurnedBuildingIsPickedInItsOwnAxes()
        {
            // Turned a quarter: depth now along X (half 10 m), width along Z (half 5 m).
            Assert.That(Hit(0f, 6f, 50f, 1f, 0f, 0f, 1f, 0f), Is.EqualTo(90f).Within(1e-4f));
            Assert.That(Hit(0f, 6f, 57f, 1f, 0f, 0f, 1f, 0f), Is.EqualTo(InspectMaths.Miss), "57 is outside a half width of 5");
        }

        [Test]
        public void AStartInsideCountsAsDistanceZero()
        {
            Assert.That(Hit(100f, 6f, 50f, 1f, 0f, 0f), Is.EqualTo(0f));
        }

        [Test]
        public void AHitBehindTheGroundIsHidden()
        {
            Assert.That(InspectMaths.InFrontOfGround(40f, 50f), Is.True);
            Assert.That(InspectMaths.InFrontOfGround(51f, 50f), Is.True, "a little slack for slopes");
            Assert.That(InspectMaths.InFrontOfGround(60f, 50f), Is.False);
            Assert.That(InspectMaths.InFrontOfGround(InspectMaths.Miss, 50f), Is.False);
        }

        [Test]
        public void ABuildingNeverConnectedIsToldFromAnOutage()
        {
            Fact never = BuildingFacts.Power(PowerService.NotConnected, neverConnected: true);
            Fact notYet = BuildingFacts.Power(PowerService.NotConnected, neverConnected: false);
            Fact tripped = BuildingFacts.Power(PowerService.Tripped, neverConnected: false);
            Assert.That(never.English, Does.StartWith("Never connected"));
            Assert.That(never.Tone, Is.EqualTo(FactTone.Bad));
            Assert.That(notYet.English, Is.Not.EqualTo(never.English));
            Assert.That(tripped.English, Does.Contain("tripped"));
            Assert.That(BuildingFacts.Power(PowerService.On, true).Tone, Is.EqualTo(FactTone.Good), "served now: the old record does not matter");

            Assert.That(BuildingFacts.Water(WaterService.NotConnected, true).English, Does.StartWith("Never connected"));
            Assert.That(BuildingFacts.Water(WaterService.LowPressure, false).Tone, Is.EqualTo(FactTone.Warning));
            Assert.That(BuildingFacts.Water(WaterService.LowPressure, false).English, Does.Contain("pumping station"), "it says what would help");
            Assert.That(BuildingFacts.Sewage(DrainService.NotConnected, true).English, Does.StartWith("Never connected"));
            Assert.That(BuildingFacts.Sewage(DrainService.BackedUp, false).Tone, Is.EqualTo(FactTone.Bad));
        }

        [Test]
        public void EveryStateHasAText()
        {
            foreach (PowerService s in System.Enum.GetValues(typeof(PowerService)))
            {
                Assert.That(BuildingFacts.Power(s, false).English, Is.Not.Empty);
                Assert.That(BuildingFacts.Line(s).English, Is.Not.Empty);
            }

            foreach (WaterService s in System.Enum.GetValues(typeof(WaterService)))
            {
                Assert.That(BuildingFacts.Water(s, false).English, Is.Not.Empty);
            }

            foreach (DrainService s in System.Enum.GetValues(typeof(DrainService)))
            {
                Assert.That(BuildingFacts.Sewage(s, false).English, Is.Not.Empty);
            }

            foreach (SitePhase p in System.Enum.GetValues(typeof(SitePhase)))
            {
                Assert.That(BuildingFacts.Phase(p), Is.Not.Empty);
            }

            foreach (DemolitionPhase p in System.Enum.GetValues(typeof(DemolitionPhase)))
            {
                Assert.That(BuildingFacts.Demolition(p), Is.Not.Empty);
            }

            for (int use = 0; use < 5; use++)
            {
                Assert.That(BuildingFacts.Use(use), Is.Not.EqualTo(BuildingFacts.Use(99)));
            }
        }

        [Test]
        public void HeatingNamesItsSourceAndACut()
        {
            Assert.That(BuildingFacts.Heating(1, cut: false).English, Does.Contain("gas"));
            Assert.That(BuildingFacts.Heating(1, cut: true).Tone, Is.EqualTo(FactTone.Bad));
            Assert.That(BuildingFacts.Heating(2, cut: false).English, Does.Contain("district"));
            Assert.That(BuildingFacts.Heating(0, cut: false).English, Does.Contain("electricity"));
        }

        [Test]
        public void FirmHindrancesFromTheEconomyAreTranslatable()
        {
            Assert.That(BuildingFacts.FirmHindrance(null), Is.Null);
            Assert.That(BuildingFacts.FirmHindrance("no power"), Does.EndWith("no power"));
            Assert.That(BuildingFacts.FirmHindrance("slow broadband"), Does.EndWith("slow broadband"));
            Assert.That(BuildingFacts.FirmHindrance("something new"), Is.Not.Null);
        }

        [TestCase(56L, 56.0, "{0} kbit/s")]
        [TestCase(24_000L, 24.0, "{0} Mbit/s")]
        [TestCase(1_000_000L, 1.0, "{0} Gbit/s")]
        public void SpeedsUseAReadableUnit(long kbps, double value, string format)
        {
            (double v, string f) = BuildingFacts.Speed(kbps);
            Assert.That(v, Is.EqualTo(value).Within(1e-9));
            Assert.That(f, Is.EqualTo(format));
        }
    }
}
