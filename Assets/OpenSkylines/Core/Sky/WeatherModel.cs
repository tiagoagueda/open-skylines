using System;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Sky
{
    /// <summary>Game settings the weather reads. From <c>GameSetup</c>, stored in the save.</summary>
    public struct ClimateSettings
    {
        /// <summary>Climate change: off by default. When on, the climate warms from <see cref="BaseYear"/>.</summary>
        public bool ClimateChange;

        /// <summary>Year the climate normals hold for; warming counts from here.</summary>
        public int BaseYear;

        /// <summary>Warming per year when climate change is on, °C (2.5 °C a century by default).</summary>
        public float WarmingPerYear;

        /// <summary>
        /// A drought's dry spell (issue #351, <c>Core.Disasters.Drought</c>):
        /// from this day number, for <see cref="DryDays"/> days, the weather is
        /// blocked by a persistent high. None when <see cref="DryDays"/> is 0.
        /// </summary>
        public long DryFromDay;

        public int DryDays;

        /// <summary>How dry the spell is at its height, 0 to 1 (0.8: a fifth of the usual wet days).</summary>
        public float DryStrength;

        /// <summary>Days a dry spell takes to set in and to break up.</summary>
        public const int DryRampDays = 20;

        /// <summary>
        /// How dry the spell makes a day, 0 to 1: rising over
        /// <see cref="DryRampDays"/>, holding, and easing off over the last
        /// ones. 0 outside the spell.
        /// </summary>
        public readonly float DrynessOn(long dayNumber) => Dryness(DryFromDay, DryDays, DryStrength, dayNumber);

        /// <summary><see cref="DrynessOn"/> for a spell given by its parts.</summary>
        public static float Dryness(long fromDay, int days, float strength, long dayNumber)
        {
            long t = dayNumber - fromDay;
            if (days <= 0 || t < 0 || t >= days || !(strength > 0f)) return 0f;
            float ramp = Math.Min(1f, Math.Min((t + 1) / (float)DryRampDays, (days - t) / (float)DryRampDays));
            return Math.Min(1f, strength) * ramp;
        }

        public static ClimateSettings Default => new ClimateSettings { ClimateChange = false, BaseYear = 2026, WarmingPerYear = 0.025f };
    }

    /// <summary>
    /// The weather simulation. Each midnight draws the day's plan (wet or dry,
    /// how much rain and when, thunder, fog, how warm and windy) from the
    /// climate's normals for that day of the year and from yesterday, so wet
    /// spells and warm spells last a few days; each hour then follows the plan.
    /// Over the years the simulated weather reproduces the normals.
    ///
    /// Deterministic: random numbers come from <see cref="SkyRandom"/> seeded by
    /// the world seed and the day or hour number, and nothing reads the frame
    /// rate or the update order. Plain C#, no Unity, tested as plain .NET.
    /// </summary>
    public static class WeatherModel
    {
        public const uint DayStream = 0x5EA70D01u;
        public const uint HourStream = 0x5EA70401u;

        /// <summary>How much a wet day makes the next one wet (lag-one correlation of wet days).</summary>
        public const float WetPersistence = 0.45f;

        /// <summary>Day-to-day memory of temperature anomalies.</summary>
        public const float AnomalyPersistence = 0.7f;

        /// <summary>Standard deviation of the daily temperature anomaly step, °C.</summary>
        public const float AnomalyStep = 1.6f;

        const float DaysPerMonth = 30.44f;

        /// <summary>Daily temperature shape, mean 0, from -0.5 at dawn to +0.5 mid-afternoon.</summary>
        static readonly float[] s_Diurnal = BuildDiurnal();

        static float[] BuildDiurnal()
        {
            float[] t =
            {
                -0.30f, -0.35f, -0.40f, -0.44f, -0.47f, -0.50f, -0.50f, -0.42f, -0.28f, -0.12f, 0.04f, 0.19f,
                0.32f, 0.42f, 0.48f, 0.50f, 0.47f, 0.40f, 0.29f, 0.16f, 0.04f, -0.07f, -0.16f, -0.24f,
            };
            float mean = 0f;
            foreach (float v in t)
            {
                mean += v;
            }

            mean /= t.Length;
            for (int i = 0; i < t.Length; i++)
            {
                t[i] -= mean;
            }

            return t;
        }

        public static float DiurnalShape(int hour) => s_Diurnal[((hour % 24) + 24) % 24];

        public static long HourNumber(long calendarMs) => GameCalendar.FloorDiv(calendarMs, GameCalendar.MsPerHour);

        /// <summary>Day of the year, 0 = 1 January.</summary>
        public static int DayOfYear(long dayNumber)
        {
            GameCalendar.CivilFromDays(dayNumber, out int year, out _, out _);
            return (int)(dayNumber - GameCalendar.DaysFromCivil(year, 1, 1));
        }

        /// <summary>The weather at a calendar moment for a fresh game: today's plan and this hour.</summary>
        public static WeatherState Start(Climate climate, uint worldSeed, long calendarMs, in ClimateSettings settings)
        {
            long hour = HourNumber(calendarMs);
            long day = GameCalendar.FloorDiv(hour, 24);
            var state = new WeatherState
            {
                HourNumber = hour - 1,
                DayNumber = day - 1,
                WindFrom = climate.WindFrom[0],
                Visibility = 30000f,
            };

            // Warm up over the previous days so the anomalies, the snow on the
            // ground and the wet spell are already under way on the first hour.
            const int warmUpDays = 10;
            state.DayNumber = day - warmUpDays - 1;
            for (long h = (day - warmUpDays) * 24; h <= hour; h++)
            {
                Advance(ref state, climate, worldSeed, h, settings);
            }

            return state;
        }

        /// <summary>
        /// Moves the weather to a calendar hour. Normally the next hour; after a
        /// jump in time (the console's time command) the hours in between are
        /// simulated, up to two days, and a longer jump starts afresh.
        /// </summary>
        public static void AdvanceTo(ref WeatherState state, Climate climate, uint worldSeed, long hourNumber, in ClimateSettings settings)
        {
            if (hourNumber <= state.HourNumber)
            {
                return;
            }

            if (hourNumber - state.HourNumber > 48)
            {
                WeatherOverride kept = state.Override;
                long until = state.OverrideUntilHour;
                state = Start(climate, worldSeed, hourNumber * GameCalendar.MsPerHour, settings);
                if (until > hourNumber)
                {
                    state.Override = kept;
                    state.OverrideUntilHour = until;
                    Advance(ref state, climate, worldSeed, hourNumber, settings, recompute: true);
                }

                return;
            }

            for (long h = state.HourNumber + 1; h <= hourNumber; h++)
            {
                Advance(ref state, climate, worldSeed, h, settings);
            }
        }

        /// <summary>Computes the weather for <paramref name="hourNumber"/>, the hour after the state's.</summary>
        public static void Advance(ref WeatherState s, Climate climate, uint worldSeed, long hourNumber, in ClimateSettings settings, bool recompute = false)
        {
            long day = GameCalendar.FloorDiv(hourNumber, 24);
            int hour = (int)(hourNumber - day * 24);
            int doy = DayOfYear(day);

            GameCalendar.CivilFromDays(day, out int year, out int month, out _);
            s.Warming = settings.ClimateChange ? Math.Max(0, year - settings.BaseYear) * settings.WarmingPerYear : 0f;

            if (day != s.DayNumber)
            {
                PlanDay(ref s, climate, worldSeed, day, doy, month - 1, settings.DrynessOn(day));
            }

            var random = new SkyRandom(worldSeed, HourStream, hourNumber);

            // Precipitation from the day's plan.
            int sinceStart = hour - s.RainStartHour;
            bool raining = s.DayWet && sinceStart >= 0 && sinceStart < s.RainHours;
            float rate = 0f;
            if (raining)
            {
                // Heavier in the middle of the spell; dividing by the weights' sum keeps the day's total.
                float weightSum = 0f;
                for (int i = 0; i < s.RainHours; i++)
                {
                    weightSum += RainWeight(i, s.RainHours);
                }

                rate = s.DayAmount * RainWeight(sinceStart, s.RainHours) / weightSum * random.Range(0.7f, 1.3f);
            }

            // Clouds: thick around the rain, otherwise the day's base, eased hour to hour.
            bool nearRain = s.DayWet && sinceStart >= -3 && sinceStart < s.RainHours + 2;
            float cloudTarget = raining ? 0.97f
                : nearRain ? 0.8f
                : s.DayStorm && hour >= 11 ? 0.6f
                : Climate.Clamp01(s.DayCloudBase + random.Normal() * 0.08f);
            float cloud = s.HourNumber == hourNumber - 1 || recompute
                ? Climate.Lerp(s.CloudCover, cloudTarget, 0.6f)
                : cloudTarget;

            // Temperature: the day's normal, its anomaly, and the daily swing, smaller under cloud.
            float normal = Climate.Daily(climate.MeanTemperature, doy) + s.Warming;
            float range = Climate.Daily(climate.DailyRange, doy) * (1f - 0.6f * cloud);
            float temperature = normal + s.DayTemperatureAnomaly + range * DiurnalShape(hour) - (raining ? 1f : 0f)
                                + random.Normal() * 0.3f;

            // Wind: the day's strength, stronger in the afternoon and in storms.
            float meanWind = Climate.Daily(climate.WindSpeed, doy) * s.DayWindFactor;
            float wind = meanWind * (0.8f + 0.4f * (DiurnalShape(hour) + 0.5f)) * random.Range(0.85f, 1.15f);
            bool stormHour = raining && s.DayStorm;
            if (stormHour)
            {
                wind *= 1.8f;
            }

            float gust = wind * (stormHour ? 2.0f : 1.4f + 0.3f * random.NextFloat());
            float windFrom = Astronomy.Wrap360Float(s.DayWindFrom + random.Normal() * 10f);

            // Fog on calm, clear mornings of a fog day.
            float visibility = 30000f;
            bool fogHour = s.DayFog && hour >= 2 && hour <= 10 && wind < 5f && !raining;
            if (fogHour)
            {
                // Densest just after dawn.
                visibility = 150f + Math.Abs(hour - 6.5f) * 160f;
            }

            int lightning = stormHour ? 1 + random.Range(0, 20) : 0;

            ApplyOverride(ref s, hourNumber, ref temperature, ref cloud, ref rate, ref wind, ref gust, ref visibility, ref lightning, random.NextFloat());

            PrecipitationKind kind = KindOf(rate, temperature);
            if (kind == PrecipitationKind.None)
            {
                rate = 0f;
            }

            if (rate > 0f)
            {
                float precipitationVisibility = kind == PrecipitationKind.Snow ? 4000f / (1f + rate) : 20000f / (1f + rate);
                visibility = Math.Min(visibility, precipitationVisibility);
            }

            // The ground: snow piles up below freezing and melts above it; rain wets the streets, sun and wind dry them.
            if (!recompute)
            {
                if (kind == PrecipitationKind.Snow)
                {
                    s.SnowWater += rate;
                }
                else if (kind == PrecipitationKind.Sleet)
                {
                    s.SnowWater += rate * 0.3f;
                }

                if (temperature > 0f && s.SnowWater > 0f)
                {
                    float melt = 0.15f * temperature + (kind == PrecipitationKind.Rain ? 0.0125f * rate * temperature : 0f);
                    s.SnowWater = Math.Max(0f, s.SnowWater - melt);
                }

                if (rate > 0f && kind != PrecipitationKind.Snow)
                {
                    s.GroundWetness = Climate.Clamp01(s.GroundWetness + rate * 0.2f);
                }
                else
                {
                    float drying = (0.01f + 0.004f * Math.Max(temperature, 0f) + 0.004f * wind) * (1f - 0.5f * cloud);
                    s.GroundWetness = Math.Max(0f, s.GroundWetness - drying);
                }

                s.RecentPrecipitation = s.RecentPrecipitation * (23f / 24f) + rate;
            }

            float humidity = fogHour || visibility < 1000f ? 0.98f
                : rate > 0f ? 0.92f
                : Climate.Clamp01(0.55f + 0.3f * cloud - 0.25f * (DiurnalShape(hour) + 0.5f) * (1f - cloud));

            s.HourNumber = hourNumber;
            s.Temperature = temperature;
            s.CloudCover = cloud;
            s.PrecipitationRate = rate;
            s.PrecipitationKind = kind;
            s.Visibility = visibility;
            s.WindSpeed = wind;
            s.WindGust = gust;
            s.WindFrom = windFrom;
            s.Humidity = humidity;
            s.LightningStrikes = lightning;
            s.Condition = Classify(s);
        }

        /// <summary>Rain, sleet or snow by the temperature; none below 0.05 mm/h.</summary>
        static PrecipitationKind KindOf(float rate, float temperature) =>
            rate <= 0.05f ? PrecipitationKind.None
            : temperature <= 0.5f ? PrecipitationKind.Snow
            : temperature < 2.5f ? PrecipitationKind.Sleet
            : PrecipitationKind.Rain;

        /// <summary>
        /// How forced weather would look this hour, for photo mode: the same
        /// numbers as <see cref="SetOverride"/> on a copy of the hour, with the
        /// ground made to match at once (wet streets in rain, snow lying in
        /// snow, dry under a clear sky) instead of over the hours. The real
        /// weather is not touched; <see cref="WeatherOverride.None"/> gives it back.
        /// </summary>
        public static WeatherState Preview(in WeatherState now, WeatherOverride kind)
        {
            WeatherState s = now;
            if (kind == WeatherOverride.None)
            {
                return s;
            }

            // Start from a dry hour with clear air, so the city's own rain or fog does not leak into the picture.
            float temperature = s.Temperature, cloud = s.CloudCover, rate = 0f, wind = s.WindSpeed, gust = s.WindGust, visibility = 30000f;
            int lightning = 0;
            s.Override = kind;
            s.OverrideUntilHour = s.HourNumber + 1;
            ApplyOverride(ref s, s.HourNumber, ref temperature, ref cloud, ref rate, ref wind, ref gust, ref visibility, ref lightning, 0.5f);
            s.Override = now.Override;
            s.OverrideUntilHour = now.OverrideUntilHour;

            PrecipitationKind precipitation = KindOf(rate, temperature);
            if (precipitation == PrecipitationKind.None)
            {
                rate = 0f;
            }
            else
            {
                visibility = Math.Min(visibility, precipitation == PrecipitationKind.Snow ? 4000f / (1f + rate) : 20000f / (1f + rate));
            }

            switch (kind)
            {
                case WeatherOverride.Clear:
                case WeatherOverride.Heat:
                    s.GroundWetness = 0f;
                    break;
                case WeatherOverride.Rain:
                case WeatherOverride.HeavyRain:
                case WeatherOverride.Storm:
                    s.GroundWetness = 1f;
                    break;
                case WeatherOverride.Snow:
                    // About 5 cm of fresh snow: enough to cover the lowlands.
                    s.SnowWater = Math.Max(s.SnowWater, 5f);
                    s.GroundWetness = Math.Max(s.GroundWetness, 0.3f);
                    break;
            }

            s.Temperature = temperature;
            s.CloudCover = cloud;
            s.PrecipitationRate = rate;
            s.PrecipitationKind = precipitation;
            s.Visibility = visibility;
            s.WindSpeed = wind;
            s.WindGust = gust;
            s.LightningStrikes = lightning;
            s.Humidity = visibility < 1000f ? 0.98f : rate > 0f ? 0.92f : s.Humidity;
            s.Condition = Classify(s);
            return s;
        }

        static float RainWeight(int hourOfSpell, int spellHours)
        {
            float middle = (spellHours - 1) * 0.5f;
            float shape = spellHours <= 1 ? 1f : 1f - Math.Abs(hourOfSpell - middle) / (middle + 1f);
            return 0.6f + 0.8f * shape;
        }

        /// <summary>Wet days a drought's dry spell takes away at full dryness (<see cref="ClimateSettings.DrynessOn"/>), share.</summary>
        public const float DryWetDayCut = 0.8f;

        /// <summary>Rain a wet day in a dry spell loses at full dryness, share.</summary>
        public const float DryAmountCut = 0.3f;

        /// <summary>Daily push on the temperature anomaly at full dryness, °C (about 2 °C warmer once it has built up; more in summer).</summary>
        public const float DryWarmthStep = 0.6f;

        /// <summary>
        /// Draws the day's plan at midnight from the climate and yesterday's
        /// weather. <paramref name="dryness"/> is a drought's dry spell (issue
        /// #351): fewer and lighter wet days, clearer and warmer dry ones.
        /// </summary>
        static void PlanDay(ref WeatherState s, Climate climate, uint worldSeed, long day, int doy, int monthIndex, float dryness)
        {
            bool yesterdayWet = s.DayWet;
            bool continuous = s.DayNumber == day - 1;
            var random = new SkyRandom(worldSeed, DayStream, day);

            float wetChance = Climate.Clamp01(Climate.Daily(climate.WetDays, doy) / DaysPerMonth);
            float summer = SummerWeight(climate, doy);
            if (s.Warming > 0f)
            {
                // Drier summers as the climate warms.
                wetChance *= Math.Max(0.5f, 1f - 0.04f * s.Warming * summer);
            }

            if (dryness > 0f)
            {
                // A blocking high: most fronts pass the map by.
                wetChance *= 1f - DryWetDayCut * dryness;
            }

            float chance = continuous
                ? yesterdayWet ? wetChance + WetPersistence * (1f - wetChance) : wetChance * (1f - WetPersistence)
                : wetChance;
            bool wet = random.Chance(chance);

            float wetDays = Climate.Daily(climate.WetDays, doy);
            float meanAmount = wetDays > 0.01f ? Climate.Daily(climate.Precipitation, doy) / wetDays : 0f;
            float thunder = wetDays > 0.01f ? Climate.Clamp01(Climate.Daily(climate.ThunderDays, doy) / wetDays) : 0f;
            float fogChance = Climate.Clamp01(Climate.Daily(climate.FogDays, doy) / DaysPerMonth);

            // Draw every number every day, so a change in one choice does not shift the others.
            float amountDraw = random.Exponential(1f);
            float thunderDraw = random.NextFloat();
            float fogDraw = random.NextFloat();
            int stormStart = random.Range(12, 19);
            int start = random.Range(0, 24);
            float lengthDraw = random.Range(0.6f, 1.4f);
            float anomalyDraw = random.Normal();
            float windDraw = random.Normal();
            float windDirDraw = random.Normal();
            float cloudDraw = random.Normal();

            s.DayNumber = day;
            s.DayWet = wet;
            s.DayStorm = wet && thunderDraw < thunder * (1f + 0.1f * s.Warming);
            s.DayAmount = wet ? Math.Max(1f, meanAmount * amountDraw * (s.DayStorm ? 1.5f : 1f) * (1f + 0.04f * s.Warming) * (1f - DryAmountCut * dryness)) : 0f;
            if (s.DayStorm)
            {
                s.RainStartHour = (byte)stormStart;
                s.RainHours = (byte)Math.Max(1, Math.Min(4, (int)(2.5f * lengthDraw + 0.5f)));
            }
            else
            {
                s.RainStartHour = (byte)start;
                int hours = (int)(Math.Min(16f, 2f + s.DayAmount * 0.5f) * lengthDraw + 0.5f);
                s.RainHours = (byte)Math.Max(1, Math.Min(24 - start, hours));
            }

            // Fog belongs to dry, calm days; its chance is the climate's fog days over the dry days.
            s.DayFog = !wet && fogDraw < Climate.Clamp01(fogChance / Math.Max(0.05f, 1f - wetChance));

            float previousAnomaly = continuous ? s.DayTemperatureAnomaly : 0f;
            s.DayTemperatureAnomaly = AnomalyPersistence * previousAnomaly + AnomalyStep * anomalyDraw
                                      - (wet ? 1.0f * summer : 0f)
                                      + s.Warming * 0.3f * summer
                                      + DryWarmthStep * dryness * (0.5f + 0.5f * summer);

            s.DayWindFactor = (float)Math.Exp(0.3f * windDraw) * (wet ? 1.25f : 1f) * (s.DayStorm ? 1.3f : 1f);
            s.DayWindFrom = Astronomy.Wrap360Float(climate.WindFrom[monthIndex] + (wet ? WetWindShift(climate) : 0f) + windDirDraw * 30f);
            s.DayCloudBase = wet ? 0.75f : Climate.Clamp01(0.1f + 0.9f * wetChance + 0.22f * cloudDraw);
        }

        /// <summary>
        /// Rain in the middle latitudes comes with fronts from the ocean: turn the
        /// wind towards the south-west on wet days (north-west in the south).
        /// </summary>
        static float WetWindShift(Climate climate) => climate.Southern ? -40f : 0f;

        /// <summary>0 in the coldest part of the year, 1 in the warmest.</summary>
        static float SummerWeight(Climate climate, int doy)
        {
            float min = float.MaxValue, max = float.MinValue;
            foreach (float t in climate.MeanTemperature)
            {
                min = Math.Min(min, t);
                max = Math.Max(max, t);
            }

            return max - min < 0.5f ? 0.5f : Climate.Clamp01((Climate.Daily(climate.MeanTemperature, doy) - min) / (max - min));
        }

        static void ApplyOverride(ref WeatherState s, long hourNumber, ref float temperature, ref float cloud, ref float rate,
            ref float wind, ref float gust, ref float visibility, ref int lightning, float draw)
        {
            if (s.Override == WeatherOverride.None)
            {
                return;
            }

            if (hourNumber >= s.OverrideUntilHour)
            {
                s.Override = WeatherOverride.None;
                return;
            }

            switch (s.Override)
            {
                case WeatherOverride.Clear:
                    cloud = 0.05f;
                    rate = 0f;
                    visibility = 30000f;
                    lightning = 0;
                    break;
                case WeatherOverride.Cloudy:
                    cloud = 0.92f;
                    rate = 0f;
                    lightning = 0;
                    break;
                case WeatherOverride.Fog:
                    cloud = Math.Max(cloud, 0.3f);
                    rate = 0f;
                    wind = Math.Min(wind, 1.5f);
                    gust = wind * 1.4f;
                    visibility = 180f;
                    lightning = 0;
                    break;
                case WeatherOverride.Rain:
                    cloud = 0.97f;
                    rate = 2.5f;
                    temperature = Math.Max(temperature, 4f);
                    lightning = 0;
                    break;
                case WeatherOverride.HeavyRain:
                    cloud = 1f;
                    rate = 15f;
                    temperature = Math.Max(temperature, 4f);
                    wind = Math.Max(wind, 8f);
                    gust = wind * 1.7f;
                    lightning = 0;
                    break;
                case WeatherOverride.Snow:
                    cloud = 1f;
                    rate = 2f;
                    temperature = Math.Min(temperature, -1.5f);
                    lightning = 0;
                    break;
                case WeatherOverride.Storm:
                    cloud = 1f;
                    rate = 20f;
                    temperature = Math.Max(temperature, 6f);
                    wind = Math.Max(wind, 16f);
                    gust = Math.Max(gust, 28f);
                    lightning = 5 + (int)(draw * 25f);
                    break;
                case WeatherOverride.Wind:
                    wind = Math.Max(wind, 15f);
                    gust = Math.Max(gust, 25f);
                    break;
                case WeatherOverride.Heat:
                    temperature += 10f;
                    cloud = Math.Min(cloud, 0.1f);
                    rate = 0f;
                    break;
                case WeatherOverride.Cold:
                    temperature -= 12f;
                    break;
            }
        }

        /// <summary>One word for the weather.</summary>
        public static WeatherCondition Classify(in WeatherState s)
        {
            if (s.LightningStrikes > 0)
            {
                return WeatherCondition.Thunderstorm;
            }

            if (s.PrecipitationRate > 0.05f)
            {
                switch (s.PrecipitationKind)
                {
                    case PrecipitationKind.Snow: return WeatherCondition.Snow;
                    case PrecipitationKind.Sleet: return WeatherCondition.Sleet;
                    default:
                        return s.PrecipitationRate < 0.5f ? WeatherCondition.Drizzle
                            : s.PrecipitationRate < 6f ? WeatherCondition.Rain
                            : WeatherCondition.HeavyRain;
                }
            }

            if (s.Visibility < 1000f)
            {
                return WeatherCondition.Fog;
            }

            return s.CloudCover < 0.25f ? WeatherCondition.Clear
                : s.CloudCover < 0.7f ? WeatherCondition.PartlyCloudy
                : WeatherCondition.Overcast;
        }

        /// <summary>
        /// Forces the weather until a calendar hour and recomputes the current
        /// hour, so the change shows at once. <see cref="WeatherOverride.None"/>
        /// hands the sky back to the simulation.
        /// </summary>
        public static void SetOverride(ref WeatherState s, Climate climate, uint worldSeed, WeatherOverride kind, long untilHour, in ClimateSettings settings)
        {
            s.Override = kind;
            s.OverrideUntilHour = kind == WeatherOverride.None ? 0 : untilHour;
            long hour = s.HourNumber;
            Advance(ref s, climate, worldSeed, hour, settings, recompute: true);
        }
    }
}
