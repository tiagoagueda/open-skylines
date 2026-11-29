using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Sky
{
    /// <summary>One light worth taking a picture in: a height of the sun, on its way up or down, under a chosen sky.</summary>
    public sealed class PhotoLightPreset
    {
        public readonly string Id;

        /// <summary>The button's text, in English.</summary>
        [Localised] public readonly string Name;

        /// <summary>The sun's height above the horizon, degrees; NaN for the highest it gets that day.</summary>
        public readonly double SunElevation;

        /// <summary>On the sun's way up (morning) rather than down (evening).</summary>
        public readonly bool Rising;

        public readonly WeatherOverride Weather;

        public PhotoLightPreset(string id, [Localised] string name, double sunElevation, bool rising, WeatherOverride weather)
        {
            Id = id;
            Name = name;
            SunElevation = sunElevation;
            Rising = rising;
            Weather = weather;
        }
    }

    /// <summary>
    /// Photo mode's one-click light presets (issue #786). Each is a height of
    /// the sun rather than an hour, so golden hour falls where the map's place
    /// and the day of the year put it, anywhere in the world. Where the sun
    /// never reaches that height that day (high latitudes), the moment that
    /// comes nearest is used. Unity-free.
    /// </summary>
    public static class PhotoLightPresets
    {
        /// <summary>In the order of the day.</summary>
        public static readonly IReadOnlyList<PhotoLightPreset> All = new[]
        {
            new PhotoLightPreset("sunrise", Translations.Mark("Sunrise"), 0.5, true, WeatherOverride.Clear),
            new PhotoLightPreset("golden_morning", Translations.Mark("Golden morning"), 5.0, true, WeatherOverride.Clear),
            new PhotoLightPreset("noon", Translations.Mark("High noon"), double.NaN, false, WeatherOverride.Clear),
            new PhotoLightPreset("golden_evening", Translations.Mark("Golden evening"), 5.0, false, WeatherOverride.Clear),
            new PhotoLightPreset("sunset", Translations.Mark("Sunset"), 0.0, false, WeatherOverride.Clear),
            new PhotoLightPreset("blue_hour", Translations.Mark("Blue hour"), -5.0, false, WeatherOverride.Clear),
            new PhotoLightPreset("night", Translations.Mark("City lights"), -12.0, false, WeatherOverride.Clear),
        };

        const int MinutesPerDay = 24 * 60;

        /// <summary>
        /// The minute of the day (0 to 1439) the preset's light falls on, given
        /// the sun's height in degrees at each minute of that day.
        /// </summary>
        public static int MinuteOf(PhotoLightPreset preset, Func<int, double> sunElevationAtMinute)
        {
            if (preset == null) throw new ArgumentNullException(nameof(preset));
            if (sunElevationAtMinute == null) throw new ArgumentNullException(nameof(sunElevationAtMinute));

            var sun = new double[MinutesPerDay];
            int highest = 0;
            for (int m = 0; m < MinutesPerDay; m++)
            {
                sun[m] = sunElevationAtMinute(m);
                if (sun[m] > sun[highest]) highest = m;
            }

            double wanted = preset.SunElevation;
            if (double.IsNaN(wanted)) return highest;

            // The minute the sun passes that height going the right way; the day wraps, for places whose evening runs past midnight.
            for (int k = 0; k < MinutesPerDay; k++)
            {
                // Mornings are looked for up to noon, evenings from noon on.
                int m = preset.Rising ? (highest - k + MinutesPerDay) % MinutesPerDay : (highest + k) % MinutesPerDay;
                int earlier = (m - 1 + MinutesPerDay) % MinutesPerDay;
                bool crosses = preset.Rising
                    ? sun[earlier] < wanted && sun[m] >= wanted
                    : sun[earlier] > wanted && sun[m] <= wanted;
                if (crosses) return m;
            }

            // The sun never gets there today: the nearest it comes, on the preset's side of noon.
            int best = highest;
            for (int k = 0; k < MinutesPerDay / 2; k++)
            {
                int m = preset.Rising ? (highest - k + MinutesPerDay) % MinutesPerDay : (highest + k) % MinutesPerDay;
                if (Math.Abs(sun[m] - wanted) < Math.Abs(sun[best] - wanted)) best = m;
            }

            return best;
        }

        /// <summary>The calendar moment of the preset's light on the day of <paramref name="calendarMs"/> at a place.</summary>
        public static long TimeOn(PhotoLightPreset preset, long calendarMs, Func<long, double> sunElevationAt)
        {
            long dayStart = GameCalendar.DayNumber(calendarMs) * GameCalendar.MsPerDay;
            return dayStart + MinuteOf(preset, m => sunElevationAt(dayStart + m * (long)GameCalendar.MsPerMinute)) * (long)GameCalendar.MsPerMinute;
        }
    }
}
