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

        // ---------------- People, growth and the economy (issue #339) ----------------

        /// <summary>Hour of the day whose weather stands for the whole day in <see cref="DayOutlook"/>: mid-afternoon, the day's warmest.</summary>
        public const int OutlookHour = 15;

        /// <summary>
        /// The weather people plan a day by: the simulated weather moved on, on a
        /// copy, to <see cref="OutlookHour"/> of <paramref name="dayNumber"/>
        /// (forced weather included), so it carries that day's plan (wet or not,
        /// how much rain, a storm) and its afternoon temperature. A plain function
        /// of the saved weather, so it replays alike. Without a climate, or when
        /// the weather is already past that hour, the weather as it is.
        /// </summary>
        public static WeatherState DayOutlook(in WeatherState now, Climate climate, uint worldSeed, long dayNumber, in ClimateSettings settings)
        {
            WeatherState s = now;
            if (climate != null)
            {
                WeatherModel.AdvanceTo(ref s, climate, worldSeed, dayNumber * 24 + OutlookHour, settings);
            }

            return s;
        }

        /// <summary>
        /// Share of the waking day it rains or snows, 0 to 1, from the day's plan
        /// (<see cref="WeatherState.DayWet"/>, <see cref="WeatherState.RainHours"/>)
        /// or, failing that, from whether it is falling now.
        /// </summary>
        public static float WetShareOfDay(in WeatherState w)
        {
            float share = w.DayWet ? Math.Min(1f, w.RainHours / 14f) : 0f;
            return w.PrecipitationRate > 0.05f ? Math.Max(share, 0.5f) : share;
        }

        /// <summary>
        /// Like <see cref="OutdoorFactor"/> but for a whole day planned ahead
        /// (<see cref="DayOutlook"/>): the dry hours and the wet ones, weighted by
        /// how much of the day it rains, at the day's usual rate.
        /// </summary>
        public static float OutdoorDayFactor(in WeatherState outlook)
        {
            WeatherState dry = outlook;
            dry.PrecipitationRate = 0f;
            float wetShare = WetShareOfDay(outlook);
            if (wetShare <= 0f)
            {
                return OutdoorFactor(dry);
            }

            WeatherState wet = outlook;
            float dayRate = outlook.DayWet ? outlook.DayAmount / Math.Max(1, (int)outlook.RainHours) : 0f;
            wet.PrecipitationRate = Math.Max(Math.Max(outlook.PrecipitationRate, dayRate), 0.1f);
            if (outlook.DayStorm)
            {
                wet.PrecipitationRate = Math.Max(wet.PrecipitationRate, 4f);
                wet.WindSpeed = Math.Max(wet.WindSpeed, 12f);
            }

            return OutdoorFactor(dry) * (1f - wetShare) + OutdoorFactor(wet) * wetShare;
        }

        /// <summary>
        /// Leisure outings (parks, the beach, terraces, visits, going out)
        /// against a pleasant day, percent: 100 on a fine day, down to about
        /// 60 in a cold downpour. Indoor outings (cinema, restaurants, friends)
        /// keep about half of them going whatever the weather.
        /// </summary>
        public static int LeisureTripPercent(in WeatherState outlook) =>
            (int)Math.Round(45f + 55f * Math.Min(1f, OutdoorDayFactor(outlook)));

        /// <summary>
        /// Shopping trips against a dry mild day, percent: a wet day keeps some
        /// shoppers at home (they shop another day or online), a storm, deep
        /// snow, a heat wave or hard frost more. Errands still get done, so the
        /// cut is small.
        /// </summary>
        public static int ShoppingTripPercent(in WeatherState outlook)
        {
            int p = 100;
            float wetShare = WetShareOfDay(outlook);
            if (outlook.DayStorm || outlook.IsStorm) p = 75;
            else if (wetShare > 0f && outlook.DayAmount >= 10f) p = 82;
            else if (wetShare > 0f) p = 92;

            if (outlook.SnowWater > 5f) p = Math.Min(p, 75);
            if (outlook.Temperature > 35f) p = Math.Min(p, 85);
            if (outlook.Temperature < -10f) p = Math.Min(p, 85);
            return p;
        }

        /// <summary>
        /// How much longer walking feels in this weather (1 on a dry mild day):
        /// rain, snow and ice underfoot, heat and cold. Mode choice multiplies
        /// the walking time by it, so short walks hold up and long ones give way
        /// to the bus or the car.
        /// </summary>
        public static float WalkWeatherFactor(in WeatherState w)
        {
            float f = 1f;
            if (w.PrecipitationRate > 0.05f) f += w.PrecipitationRate < 1f ? 0.2f : w.PrecipitationRate < 4f ? 0.4f : 0.8f;
            if (w.SnowWater > 1f || (w.Temperature < 0.5f && w.GroundWetness > 0.3f)) f += 0.3f;
            if (w.Temperature > 32f) f += 0.04f * (w.Temperature - 32f);
            if (w.Temperature < 0f) f += 0.02f * -w.Temperature;
            return Math.Min(f, 3f);
        }

        /// <summary>
        /// How much longer cycling feels in this weather (1 on a dry mild day):
        /// cyclists mind rain, wind, snow and ice more than walkers.
        /// </summary>
        public static float BikeWeatherFactor(in WeatherState w)
        {
            float f = 1f;
            if (w.PrecipitationRate > 0.05f) f += w.PrecipitationRate < 1f ? 0.4f : w.PrecipitationRate < 4f ? 0.9f : 1.8f;
            if (w.SnowWater > 1f || (w.Temperature < 0.5f && w.GroundWetness > 0.3f)) f += 1.2f;
            if (w.WindSpeed > 8f) f += 0.06f * (w.WindSpeed - 8f);
            if (w.Temperature > 30f) f += 0.05f * (w.Temperature - 30f);
            if (w.Temperature < 5f) f += 0.03f * (5f - w.Temperature);
            return Math.Min(f, 4f);
        }

        /// <summary>
        /// Share of an hour's building work done in this weather, 0 to 1: work
        /// stops in storms and gales (cranes are stood down above about 20 m/s
        /// gusts), heavy rain and snowfall; rain and hard frost (no concrete
        /// pours) slow it; a heat wave shortens the working day.
        /// </summary>
        public static float ConstructionWorkFactor(in WeatherState w)
        {
            float f = 1f;
            switch (w.Condition)
            {
                case WeatherCondition.Thunderstorm: f = 0f; break;
                case WeatherCondition.HeavyRain: f = 0.3f; break;
                case WeatherCondition.Snow: f = 0.3f; break;
                case WeatherCondition.Sleet: f = 0.5f; break;
                case WeatherCondition.Rain: f = 0.6f; break;
                case WeatherCondition.Drizzle: f = 0.9f; break;
            }

            if (w.WindGust > 20f) f = Math.Min(f, 0.3f);
            if (w.SnowWater > 10f) f = Math.Min(f, 0.5f);
            if (w.Temperature < -10f) f = Math.Min(f, 0.3f);
            else if (w.Temperature < -2f) f = Math.Min(f, 0.6f);
            if (w.Temperature > 38f) f = Math.Min(f, 0.6f);
            else if (w.Temperature > 33f) f = Math.Min(f, 0.85f);
            return f;
        }

        /// <summary>
        /// Field work done on farms this hour, thousandths: waterlogged fields,
        /// snow and frost stop most of it, a storm all; heat slows it.
        /// </summary>
        public static int FieldWorkPermille(in WeatherState w)
        {
            int p = 1000;
            if (w.IsStorm) p = 400;
            else if (w.PrecipitationRate >= 4f) p = 600;
            else if (w.PrecipitationRate > 0.5f) p = 850;

            if (w.SnowWater > 5f) p = Math.Min(p, 500);
            if (w.Temperature < -5f) p = Math.Min(p, 700);
            if (w.Temperature > 36f) p = Math.Min(p, 800);
            return p;
        }

        /// <summary>
        /// Work fishing boats do at sea this hour, thousandths (issue #218): a
        /// gale (17 m/s, force 8) keeps them all in, a near gale (14 m/s) more
        /// than half, a strong breeze (11 m/s) some; thunderstorms and thick fog
        /// keep many in too.
        /// </summary>
        public static int SeaWorkPermille(in WeatherState w)
        {
            int p = 1000;
            if (w.WindSpeed >= 17.2f) return 0;
            if (w.WindSpeed >= 13.9f) p = 400;
            else if (w.WindSpeed >= 10.8f) p = 800;

            if (w.IsStorm) p = Math.Min(p, 300);
            if (w.Visibility < 200f) p = Math.Min(p, 700);
            return p;
        }

        /// <summary>
        /// Spending on goods that are not essentials (clothes, furniture,
        /// leisure, eating out) this hour, thousandths: some is put off or goes
        /// elsewhere in bad weather. Essentials are bought whatever the weather.
        /// </summary>
        public static int DiscretionarySpendingPermille(in WeatherState w)
        {
            int p = 1000;
            if (w.IsStorm) p = 850;
            else if (w.PrecipitationRate >= 4f) p = 880;
            else if (w.PrecipitationRate > 0.5f) p = 940;

            if (w.SnowWater > 5f) p = Math.Min(p, 850);
            if (w.Temperature > 35f) p = Math.Min(p, 920);
            return p;
        }

        /// <summary>
        /// Deaths against an ordinary day, percent: heat waves kill (about 4 %
        /// more per degree of afternoon heat above 30 °C, as in the European
        /// heat-health studies) and so does hard cold, less sharply (about
        /// 1.5 % per degree below 0 °C). 100 to 250. The excess is almost all
        /// among the old, who are also almost all of the deaths, so the people
        /// model scales everyone's daily risk by it.
        /// </summary>
        public static int HeatColdMortalityPercent(in WeatherState outlook)
        {
            float extra = 0f;
            if (outlook.Temperature > 30f) extra += 4f * (outlook.Temperature - 30f);
            if (outlook.Temperature < 0f) extra += 1.5f * -outlook.Temperature;
            return (int)Math.Round(Math.Min(250f, 100f + extra));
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
