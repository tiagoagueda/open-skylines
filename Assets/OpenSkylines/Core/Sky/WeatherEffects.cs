using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// What the weather means for other systems, as plain numbers they can
    /// multiply into their own models: energy and water demand (utilities),
    /// road speeds (traffic), solar and wind power, storm drains, how many
    /// people want to be outdoors (leisure, tourism). The weather system owns
    /// the weather; these are only readings of it, so every system agrees on
    /// what "hot" or "heavy rain" means.
    /// </summary>
    public static class WeatherEffects
    {
        /// <summary>Below this outdoor temperature buildings need heating, °C (the usual degree-day base).</summary>
        public const float HeatingBase = 15.5f;

        /// <summary>Above this outdoor temperature buildings that have it switch on cooling, °C.</summary>
        public const float CoolingBase = 22f;

        /// <summary>Degrees of heating needed this hour.</summary>
        public static float HeatingDegrees(in WeatherState w) => Math.Max(0f, HeatingBase - w.Temperature);

        /// <summary>Degrees of cooling needed this hour.</summary>
        public static float CoolingDegrees(in WeatherState w) => Math.Max(0f, w.Temperature - CoolingBase);

        /// <summary>
        /// Electricity demand against a mild dry day (1): about 2 % more per
        /// degree of heating (heat pumps and electric heaters) and 3 % more per
        /// degree of cooling (air conditioning).
        /// </summary>
        public static float ElectricityDemandFactor(in WeatherState w) =>
            1f + 0.02f * HeatingDegrees(w) + 0.03f * CoolingDegrees(w);

        /// <summary>Gas or district-heating demand for space heating, against a mild day (1).</summary>
        public static float HeatingDemandFactor(in WeatherState w) => 1f + 0.06f * HeatingDegrees(w);

        /// <summary>
        /// Water demand against a mild day (1): heat raises it (showers,
        /// gardens, pools), rain lowers it (no watering). Clamped to 0.8-1.5.
        /// </summary>
        public static float WaterDemandFactor(in WeatherState w)
        {
            float f = 1f + 0.03f * Math.Max(0f, w.Temperature - 20f) - (w.PrecipitationRate > 0.5f ? 0.1f : 0f) - 0.05f * w.GroundWetness;
            return Math.Max(0.8f, Math.Min(1.5f, f));
        }

        /// <summary>Speed drivers keep against dry roads in daylight (1): rain, snow, ice and fog slow them.</summary>
        public static float TrafficSpeedFactor(in WeatherState w) => TrafficSpeedFactor(w, false);

        /// <summary>
        /// Speed drivers keep against dry roads in daylight (1). With
        /// <paramref name="snowPerRoad"/> the snow lying on the ground and black
        /// ice are left out: each road carries its own (<see cref="RoadSnow"/>,
        /// ploughed and gritted or not), so only what falls from the sky and fog
        /// slow the whole city.
        /// </summary>
        public static float TrafficSpeedFactor(in WeatherState w, bool snowPerRoad)
        {
            float f = 1f;
            switch (w.Condition)
            {
                case WeatherCondition.Drizzle: f = 0.95f; break;
                case WeatherCondition.Rain: f = 0.9f; break;
                case WeatherCondition.HeavyRain:
                case WeatherCondition.Thunderstorm: f = 0.8f; break;
                case WeatherCondition.Sleet: f = 0.75f; break;
                case WeatherCondition.Snow: f = 0.65f; break;
            }

            if (snowPerRoad)
            {
                // Lying snow and ice are the roads' own.
            }
            else if (w.SnowWater > 1f)
            {
                f = Math.Min(f, 0.6f);
            }
            else if (w.Temperature < 0.5f && w.GroundWetness > 0.3f)
            {
                f = Math.Min(f, 0.7f); // ice
            }

            if (w.Visibility < 1000f)
            {
                f = Math.Min(f, 0.6f + 0.3f * w.Visibility / 1000f);
            }

            return f;
        }

        /// <summary>
        /// Time gap drivers leave to the vehicle ahead against dry roads (1):
        /// the worse the road, the longer the gap. Follows the speed factor,
        /// 2.5 times its loss: 1.5 in heavy rain, 2 on snow or in thick fog
        /// (the "double the gap in the wet" of driving advice, and more).
        /// </summary>
        public static float TrafficHeadwayFactor(in WeatherState w) => TrafficHeadwayFactor(w, false);

        /// <summary>The time-gap factor that goes with <see cref="TrafficSpeedFactor(in WeatherState, bool)"/>.</summary>
        public static float TrafficHeadwayFactor(in WeatherState w, bool snowPerRoad) => 1f + 2.5f * (1f - TrafficSpeedFactor(w, snowPerRoad));

        /// <summary>
        /// Share of people who choose to be outdoors (walking, cycling, parks,
        /// terraces, tourism) against a pleasant day (1).
        /// </summary>
        public static float OutdoorFactor(in WeatherState w)
        {
            float f = 1f;
            if (w.PrecipitationRate > 0.05f)
            {
                f *= w.PrecipitationRate < 1f ? 0.7f : 0.4f;
            }

            if (w.Temperature < 10f)
            {
                f *= Math.Max(0.3f, 1f - 0.05f * (10f - w.Temperature));
            }
            else if (w.Temperature > 30f)
            {
                f *= Math.Max(0.4f, 1f - 0.06f * (w.Temperature - 30f));
            }

            if (w.WindSpeed > 10f)
            {
                f *= 0.7f;
            }

            return f;
        }

        /// <summary>
        /// Sunlight on a flat panel, W/m²: clear-sky irradiance for the sun's
        /// elevation (Haurwitz model), cut by cloud (Kasten and Czeplak).
        /// </summary>
        public static float SolarIrradiance(double sunElevationDegrees, float cloudCover)
        {
            if (sunElevationDegrees <= 0.0)
            {
                return 0f;
            }

            double sinEl = Math.Sin(Astronomy.Rad(sunElevationDegrees));
            double clear = 1098.0 * sinEl * Math.Exp(-0.057 / sinEl);
            double cloud = 1.0 - 0.75 * Math.Pow(Climate.Clamp01(cloudCover), 3.4);
            return (float)(clear * cloud);
        }

        /// <summary>
        /// Wind speed at a height (a turbine hub, a tall building), from the
        /// 10 m reading by the log law. Roughness length 0.03 m for open land,
        /// about 1 m over a city.
        /// </summary>
        public static float WindAtHeight(in WeatherState w, float heightMetres, float roughnessMetres = 0.1f)
        {
            float h = Math.Max(heightMetres, roughnessMetres * 2f);
            return (float)(w.WindSpeed * Math.Log(h / roughnessMetres) / Math.Log(10.0 / roughnessMetres));
        }

        /// <summary>
        /// Water reaching storm drains from a sealed square metre this hour,
        /// litres (mm): almost all of the rain once the ground is wet, plus melting snow.
        /// </summary>
        public static float RunoffPerSquareMetre(in WeatherState w)
        {
            float rain = w.PrecipitationKind == PrecipitationKind.Snow ? 0f : w.PrecipitationRate;
            float melt = w.SnowWater > 0f && w.Temperature > 0f ? Math.Min(w.SnowWater, 0.15f * w.Temperature) : 0f;
            return (rain + melt) * (0.6f + 0.35f * w.GroundWetness);
        }

        /// <summary>Whether roads need gritting or ploughing (road maintenance and snow clearing).</summary>
        public static bool RoadsNeedWinterService(in WeatherState w) =>
            w.SnowWater > 0.5f || (w.Temperature < 1f && w.GroundWetness > 0.2f);
    }
}
