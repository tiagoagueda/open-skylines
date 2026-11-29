using System;
using System.Linq;
using NUnit.Framework;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Tests
{
    /// <summary>Photo mode's light presets (issue #786).</summary>
    public class PhotoLightPresetsTests
    {
        static PhotoLightPreset Preset(string id) => PhotoLightPresets.All.First(p => p.Id == id);

        // A plain day: highest (50 degrees) at 12:00, lowest (-50) at midnight.
        static double Plain(int minute) => -50.0 * Math.Cos(2.0 * Math.PI * minute / 1440.0);

        [Test]
        public void MorningAndEveningFallOnTheirOwnSideOfNoon()
        {
            int morning = PhotoLightPresets.MinuteOf(Preset("golden_morning"), Plain);
            int evening = PhotoLightPresets.MinuteOf(Preset("golden_evening"), Plain);
            Assert.That(morning, Is.LessThan(12 * 60));
            Assert.That(evening, Is.GreaterThan(12 * 60));
            Assert.That(Plain(morning), Is.EqualTo(5.0).Within(0.5));
            Assert.That(Plain(evening), Is.EqualTo(5.0).Within(0.5));
            Assert.That(PhotoLightPresets.MinuteOf(Preset("noon"), Plain), Is.EqualTo(12 * 60));
        }

        [Test]
        public void TheEveningsPresetsComeInOrder()
        {
            int[] minutes = new[] { "golden_evening", "sunset", "blue_hour", "night" }
                .Select(id => PhotoLightPresets.MinuteOf(Preset(id), Plain)).ToArray();
            Assert.That(minutes, Is.Ordered);
            Assert.That(minutes.Distinct().Count(), Is.EqualTo(minutes.Length));
        }

        [Test]
        public void ASunThatNeverSetsGivesItsNearestMomentOnTheRightSide()
        {
            // The midnight sun: between 8 and 30 degrees all day.
            double Summer(int minute) => 19.0 - 11.0 * Math.Cos(2.0 * Math.PI * minute / 1440.0);
            Assert.That(Summer(PhotoLightPresets.MinuteOf(Preset("blue_hour"), Summer)), Is.EqualTo(8.0).Within(0.1));
            Assert.That(PhotoLightPresets.MinuteOf(Preset("golden_morning"), Summer), Is.LessThanOrEqualTo(12 * 60));
        }

        [Test]
        public void AnEveningAfterMidnightIsStillFound()
        {
            // The clock runs well ahead of the sun: noon at 23:00, so the golden evening falls early next morning.
            double Shifted(int minute) => Plain((minute + 13 * 60) % 1440);
            int evening = PhotoLightPresets.MinuteOf(Preset("golden_evening"), Shifted);
            Assert.That(Shifted(evening), Is.EqualTo(5.0).Within(0.5));
            Assert.That(Shifted(evening + 1), Is.LessThan(Shifted(evening)));
        }

        [Test]
        public void GoldenHourFollowsThePlaceAndTheSeason()
        {
            var zone = new MapTimeZone();
            long june = GameCalendar.ToMilliseconds(2027, 6, 21);
            long december = GameCalendar.ToMilliseconds(2027, 12, 21);
            long At(long day, double latitude) =>
                PhotoLightPresets.TimeOn(Preset("golden_evening"), day, ms => SkyNow.At(ms, latitude, 0.0, zone).Sun.ElevationDegrees) - day;

            // North of the equator June's evenings are late and December's early; south of it the other way round.
            Assert.That(At(june, 40), Is.GreaterThan(At(december, 40) + 2 * GameCalendar.MsPerHour));
            Assert.That(At(december, -35), Is.GreaterThan(At(june, -35) + GameCalendar.MsPerHour));
            long evening = june + At(june, 40);
            Assert.That(SkyNow.At(evening, 40, 0.0, zone).Sun.ElevationDegrees, Is.EqualTo(5.0).Within(0.5));
        }
    }
}
