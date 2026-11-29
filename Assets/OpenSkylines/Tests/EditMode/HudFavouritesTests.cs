using System.Linq;
using NUnit.Framework;
using OpenSkylines.UI;

namespace OpenSkylines.Tests
{
    /// <summary>The favourites bar's list (issue #695).</summary>
    public class HudFavouritesTests
    {
        [Test]
        public void TogglingPinsAtTheEndAndUnpins()
        {
            string[] pins = null;
            Assert.That(HudFavourites.Toggle(ref pins, "road.straight"), Is.True);
            Assert.That(HudFavourites.Toggle(ref pins, "road.preset.avenue"), Is.True);
            Assert.That(pins, Is.EqualTo(new[] { "road.straight", "road.preset.avenue" }));
            Assert.That(HudFavourites.Toggle(ref pins, "road.straight"), Is.True);
            Assert.That(pins, Is.EqualTo(new[] { "road.preset.avenue" }));
        }

        [Test]
        public void AFullBarTakesNoMoreButStillUnpins()
        {
            string[] pins = Enumerable.Range(0, HudFavourites.Max).Select(i => "tool." + i).ToArray();
            string[] before = pins;
            Assert.That(HudFavourites.Toggle(ref pins, "one.more"), Is.False);
            Assert.That(pins, Is.SameAs(before));
            Assert.That(HudFavourites.Toggle(ref pins, "tool.3"), Is.True);
            Assert.That(pins.Length, Is.EqualTo(HudFavourites.Max - 1));
        }

        [Test]
        public void AListFromTheSettingsFileIsCleaned()
        {
            Assert.That(HudFavourites.Clean(null), Is.Empty);
            Assert.That(HudFavourites.Clean(new[] { "a", "", null, "a", "b" }), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(HudFavourites.Clean(Enumerable.Range(0, 40).Select(i => "t" + i)).Length, Is.EqualTo(HudFavourites.Max));
        }
    }
}
