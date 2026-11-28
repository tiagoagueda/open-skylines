using System;
using System.Globalization;
using System.Linq;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Sky;
using OpenSkylines.Core.Setup;
using Unity.Entities;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Console commands for the sky: <c>time</c>, <c>weather</c> and
    /// <c>climate</c>. Changes go through the command queue
    /// (<see cref="AdvanceCalendarCommand"/>, <see cref="SetWeatherCommand"/>).
    /// </summary>
    public static class SkyConsoleCommands
    {
        public const int DefaultWeatherHours = 6;

        static readonly (string word, WeatherOverride kind)[] s_Kinds =
        {
            ("clear", WeatherOverride.Clear),
            ("cloudy", WeatherOverride.Cloudy),
            ("fog", WeatherOverride.Fog),
            ("rain", WeatherOverride.Rain),
            ("heavyrain", WeatherOverride.HeavyRain),
            ("snow", WeatherOverride.Snow),
            ("storm", WeatherOverride.Storm),
            ("wind", WeatherOverride.Wind),
            ("heat", WeatherOverride.Heat),
            ("cold", WeatherOverride.Cold),
            ("auto", WeatherOverride.None),
        };

        public static string KindWords => string.Join("|", s_Kinds.Select(k => k.word));

        public static bool TryParseKind(string word, out WeatherOverride kind)
        {
            foreach ((string w, WeatherOverride k) in s_Kinds)
            {
                if (string.Equals(w, word, StringComparison.OrdinalIgnoreCase))
                {
                    kind = k;
                    return true;
                }
            }

            kind = WeatherOverride.None;
            return false;
        }

        /// <summary>
        /// The next calendar moment after <paramref name="nowMs"/> at a time of
        /// day ("21:30", "6") or after a number of hours ("+3", "+1.5").
        /// </summary>
        public static bool TryParseTarget(string text, long nowMs, out long targetMs)
        {
            targetMs = 0;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            if (text[0] == '+')
            {
                if (!double.TryParse(text.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture, out double hours) || hours <= 0 || hours > 24 * 366)
                {
                    return false;
                }

                targetMs = nowMs + (long)(hours * GameCalendar.MsPerHour);
                return true;
            }

            string[] parts = text.Split(':');
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) || h < 0 || h > 23)
            {
                return false;
            }

            int m = 0;
            if (parts.Length > 1 && (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out m) || m < 0 || m > 59))
            {
                return false;
            }

            long day = GameCalendar.DayNumber(nowMs);
            targetMs = day * GameCalendar.MsPerDay + h * GameCalendar.MsPerHour + m * GameCalendar.MsPerMinute;
            if (targetMs <= nowMs)
            {
                targetMs += GameCalendar.MsPerDay;
            }

            return true;
        }

        static bool TryGetClock(out SimClock clock)
        {
            clock = default;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                return false;
            }

            using EntityQuery query = world.EntityManager.CreateEntityQuery(typeof(SimClock));
            return query.TryGetSingleton(out clock);
        }

        public static string DescribeSky(long calendarMs)
        {
            SkyNow sky = SkySession.SkyAt(calendarMs);
            MapTimeZone zone = SkySession.Zone;
            long midnight = GameCalendar.DayNumber(calendarMs) * GameCalendar.MsPerDay;
            long fromUtc = TimeZones.ToUtc(zone, midnight);
            long? rise = Astronomy.NextSunCrossing(fromUtc, SkySession.Latitude, SkySession.Longitude, rising: true);
            long? set = Astronomy.NextSunCrossing(fromUtc, SkySession.Latitude, SkySession.Longitude, rising: false);
            string riseText = rise.HasValue ? GameDates.Time(TimeZones.ToLocal(zone, rise.Value)) : "-";
            string setText = set.HasValue ? GameDates.Time(TimeZones.ToLocal(zone, set.Value)) : "-";
            return Translations.T("{0} {1} · sun {2}° · sunrise {3}, sunset {4} · moon {5}% lit, {6} · {7}",
                GameDates.Day(calendarMs), GameDates.Time(calendarMs), DisplayUnits.Number(sky.Sun.ElevationDegrees), riseText, setText,
                DisplayUnits.Number(sky.Moon.Illumination * 100.0), sky.Moon.Waxing ? Translations.T("waxing") : Translations.T("waning"),
                SeasonName(sky.Season));
        }

        public static string SeasonName(Season season) => season switch
        {
            Season.Spring => Translations.T("spring"),
            Season.Summer => Translations.T("summer"),
            Season.Autumn => Translations.T("autumn"),
            _ => Translations.T("winter"),
        };

        public static string ConditionName(WeatherCondition condition) => condition switch
        {
            WeatherCondition.Clear => Translations.T("Clear"),
            WeatherCondition.PartlyCloudy => Translations.T("Partly cloudy"),
            WeatherCondition.Overcast => Translations.T("Overcast"),
            WeatherCondition.Fog => Translations.T("Fog"),
            WeatherCondition.Drizzle => Translations.T("Drizzle"),
            WeatherCondition.Rain => Translations.T("Rain"),
            WeatherCondition.HeavyRain => Translations.T("Heavy rain"),
            WeatherCondition.Sleet => Translations.T("Sleet"),
            WeatherCondition.Snow => Translations.T("Snow"),
            WeatherCondition.Thunderstorm => Translations.T("Thunderstorm"),
            _ => condition.ToString(),
        };

        public static string DescribeWeather(in WeatherState w)
        {
            string visibility = w.Visibility >= 10000f ? Translations.T("over {0}", DisplayUnits.Length(10000)) : DisplayUnits.Length(w.Visibility);
            string text = Translations.T("{0}, {1}, cloud {2}%, wind {3} from {4}° (gusts {5}), visibility {6}",
                ConditionName(w.Condition), DisplayUnits.Temperature(w.Temperature), DisplayUnits.Number(w.CloudCover * 100f),
                DisplayUnits.Speed(w.WindSpeed * 3.6f), DisplayUnits.Number(w.WindFrom), DisplayUnits.Speed(w.WindGust * 3.6f), visibility);
            if (w.PrecipitationRate > 0.05f)
            {
                text += Translations.T(", {0} mm an hour", DisplayUnits.Number(w.PrecipitationRate, "0.0"));
            }

            if (w.SnowWater > 0.5f)
            {
                // TRANSLATORS: snow lying on the ground; {0} is a height such as "4 cm".
                text += Translations.T(", {0} of snow on the ground", DisplayUnits.Height(w.SnowWater * 0.01));
            }

            if (w.Override != WeatherOverride.None)
            {
                text += Translations.N((int)(w.OverrideUntilHour - w.HourNumber), " · forced for {0} more hour", " · forced for {0} more hours");
            }

            return text;
        }

        public static void Register()
        {
            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "time", Usage = "[hh:mm|+hours]",
                Help = "Shows the time, the sun and the moon; with a time, moves the calendar forward to it.",
                Run = args =>
                {
                    if (!TryGetClock(out SimClock clock))
                    {
                        return Translations.T("No game is running.");
                    }

                    if (args.Length == 0)
                    {
                        return DescribeSky(clock.CalendarMs);
                    }

                    if (!TryParseTarget(args[0], clock.CalendarMs, out long target))
                    {
                        return Translations.T("Use: time 21:30, or time +3 for three hours on.");
                    }

                    var advance = new AdvanceCalendarCommand(target);
                    if (!CommandPermissions.MayChangeRules(advance, OpenSkylines.Core.Politics.GovernanceSession.LocalPlayer))
                    {
                        // Said before trying (issue #501): the simulation would refuse it anyway.
                        return Translations.T("Moving the calendar forward is a cheat: in a game with a government only the host can, or the scenario editor.");
                    }

                    CommandQueue.Enqueue(advance);
                    return Translations.T("Moving on to {0} {1}.", GameDates.Day(target), GameDates.Time(target));
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "weather", Usage = KindWords + " [hours]",
                Help = "Shows the weather; with a kind, forces it for some hours (6 by default); auto hands it back to the simulation.",
                Run = args =>
                {
                    if (args.Length == 0)
                    {
                        return WeatherReport.HasWeather ? DescribeWeather(WeatherReport.Current) : Translations.T("No game is running.");
                    }

                    if (!TryParseKind(args[0], out WeatherOverride kind))
                    {
                        return Translations.T("Use: weather {0} [hours]", KindWords);
                    }

                    int hours = DefaultWeatherHours;
                    if (args.Length > 1 && (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out hours) || hours < 1))
                    {
                        return Translations.T("Hours must be a whole number above 0.");
                    }

                    CommandQueue.Enqueue(new SetWeatherCommand(kind, hours));
                    return kind == WeatherOverride.None
                        ? Translations.T("The weather follows the climate again.")
                        : Translations.T("Weather forced to {0} for {1} hours.", args[0].ToLowerInvariant(), hours);
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "climate", Help = "Shows the map's climate, this month's normals and whether climate change is on.",
                Run = _ =>
                {
                    Climate c = SkySession.Climate;
                    int month = TryGetClock(out SimClock clock) ? clock.Date.Month - 1 : 0;
                    return Translations.T("{0} ({1}, {2}) · {3}: mean {4}, {5} mm over {6} wet days, wind {7} · year {8} mm · climate change {9}",
                        c.Name, DisplayUnits.Number(SkySession.Latitude, "0.00"), DisplayUnits.Number(SkySession.Longitude, "0.00"),
                        GameDates.MonthName(month + 1), DisplayUnits.Temperature(c.MeanTemperature[month]),
                        DisplayUnits.Number(c.Precipitation[month]), DisplayUnits.Number(c.WetDays[month]),
                        DisplayUnits.Speed(c.WindSpeed[month] * 3.6f), DisplayUnits.Number(c.AnnualPrecipitation),
                        GameSetup.Current.ClimateChange ? Translations.T("on") : Translations.T("off"));
                },
            });

            ConsoleCommands.Register(new ConsoleCommand
            {
                Name = "winter", Usage = "[off|basic|standard|full]",
                Help = "Shows the snow on the roads and the ploughs and gritters; with a level, sets how many trucks the city keeps.",
                Run = args =>
                {
                    if (args.Length == 0)
                    {
                        return DescribeWinterService();
                    }

                    if (!Enum.TryParse(args[0], true, out WinterServiceLevel level) || !Enum.IsDefined(typeof(WinterServiceLevel), level))
                    {
                        return Translations.T("Use: winter off, basic, standard or full.");
                    }

                    CommandQueue.Enqueue(new SetWinterServiceCommand(level));
                    return Translations.T("Winter service: {0} trucks, {1} a month.",
                        RoadSnow.Trucks(level), DisplayUnits.Money(RoadSnow.FleetMonthlyCents(level) / 100.0));
                },
            });
        }

        /// <summary>The winter service level, the roads with snow or ice, and the last hour's work, for the console.</summary>
        public static string DescribeWinterService()
        {
            WinterServiceLevel level = OpenSkylines.Simulation.Traffic.RoadSnowSession.Level;
            int snowy = 0, slowed = 0;
            foreach (RoadSnowCell c in OpenSkylines.Simulation.Traffic.RoadSnowSession.Cells.Values)
            {
                if (c.Snow + c.Packed > 0.05f) snowy++;
            }

            foreach (Entity _ in OpenSkylines.Simulation.Traffic.RoadSnowSession.LossKeys) slowed++;
            WinterWork work = OpenSkylines.Simulation.Traffic.RoadSnowSession.LastWork;
            return Translations.T("Winter service {0}: {1} trucks · {2} roads with snow, {3} slowed by snow or ice · last hour {4} ploughed, {5} gritted",
                level.ToString().ToLowerInvariant(), RoadSnow.Trucks(level), snowy, slowed, work.Ploughed, work.Gritted);
        }
    }
}
