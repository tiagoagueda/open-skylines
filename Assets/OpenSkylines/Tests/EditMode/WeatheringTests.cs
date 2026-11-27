using NUnit.Framework;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Zoning;

namespace OpenSkylines.Tests
{
    /// <summary>
    /// Ageing, weathering and neglect on buildings (<see cref="Weathering"/>,
    /// issue #389): grime grows as the condition falls, abandoned buildings
    /// go dark and are boarded up, and an asset's degradation list is honoured.
    /// </summary>
    public sealed class WeatheringTests
    {
        static AssetAnimation Showing(params string[] states)
        {
            var a = new AssetAnimation();
            a.SetDegradation(states.Length == 0 ? "none" : string.Join(", ", states));
            return a;
        }

        [Test]
        public void KeptUpBuildingsLookAsNew()
        {
            Assert.That(Weathering.For(BuildingAgeing.Full, false).IsNone, Is.True);
            Assert.That(Weathering.For(BuildingAgeing.WornBelow, false).IsNone, Is.True);
            Assert.That(default(WearLook).Index, Is.EqualTo(0));
        }

        [Test]
        public void GrimeGrowsAsTheConditionFalls()
        {
            int worn = Weathering.For(BuildingAgeing.WornBelow - 1, false).Grime;
            int derelict = Weathering.For(BuildingAgeing.DerelictBelow - 1, false).Grime;
            int bottom = Weathering.For(0, false).Grime;
            Assert.That(worn, Is.EqualTo(1));
            Assert.That(derelict, Is.GreaterThan(worn));
            Assert.That(bottom, Is.GreaterThan(derelict));
            Assert.That(bottom, Is.LessThan(Weathering.GrimeSteps));
            Assert.That(Weathering.For(0, false).Dark, Is.False, "still lived in");
        }

        [Test]
        public void AbandonedBuildingsAreDarkAndBoardedUp()
        {
            WearLook look = Weathering.For(BuildingAgeing.Full, true);
            Assert.That(look.Dark, Is.True);
            Assert.That(look.Boarded, Is.True);
            Assert.That(look.Grime, Is.GreaterThanOrEqualTo(2), "left to rot, it looks at least derelict");
        }

        [Test]
        public void TheAssetsDegradationListIsHonoured()
        {
            // A monument kept pristine: never dirty nor boarded, but dark when empty.
            WearLook none = Weathering.For(0, true, Showing());
            Assert.That(((int)none.Grime, none.Boarded, none.Dark), Is.EqualTo((0, false, true)));

            WearLook ageingOnly = Weathering.For(BuildingAgeing.DerelictBelow - 1, true, Showing("ageing"));
            Assert.That(ageingOnly.Grime, Is.EqualTo(2));
            Assert.That(ageingOnly.Boarded, Is.False);

            WearLook neglectOnly = Weathering.For(BuildingAgeing.WornBelow - 1, false, Showing("neglect"));
            Assert.That(neglectOnly.IsNone, Is.True, "no ageing: stays clean while lived in");
            Assert.That(Weathering.For(BuildingAgeing.WornBelow - 1, true, Showing("neglect")).Boarded, Is.True);

            // Leaving the key out shows them all.
            Assert.That(Weathering.For(0, false, new AssetAnimation()).Grime, Is.EqualTo(3));
        }

        [Test]
        public void LooksRoundTripThroughTheirIndex()
        {
            for (int i = 0; i < 16; i++)
            {
                Assert.That(WearLook.FromIndex(i).Index, Is.EqualTo(i));
            }
        }

        [Test]
        public void WeatheringFadesAndDirtiesColours()
        {
            Assert.That(Weathering.Weather(0.9f, 0.1f, 0.1f, 0), Is.EqualTo((0.9f, 0.1f, 0.1f)));
            (float r, float g, float b) = Weathering.Weather(0.9f, 0.1f, 0.1f, 3);
            Assert.That(r, Is.LessThan(0.9f), "red fades");
            Assert.That(r - g, Is.LessThan(0.8f), "less saturated");
            (float wr, float wg, float wb) = Weathering.Weather(1f, 1f, 1f, 2);
            Assert.That(wr + wg + wb, Is.LessThan(3f), "white goes grey with dirt");
            Assert.That(Weathering.Smoothness(0.6f, 3), Is.LessThan(0.6f));
            Assert.That(Weathering.Smoothness(0.6f, 0), Is.EqualTo(0.6f));
        }
    }
}
