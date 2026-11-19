namespace OpenSkylines.Core.Sky
{
    /// <summary>What is falling from the sky.</summary>
    public enum PrecipitationKind : byte
    {
        None,
        Rain,
        Sleet,
        Snow,
    }

    /// <summary>One word for the weather, for the HUD, audio and simple rules.</summary>
    public enum WeatherCondition : byte
    {
        Clear,
        PartlyCloudy,
        Overcast,
        Fog,
        Drizzle,
        Rain,
        HeavyRain,
        Sleet,
        Snow,
        Thunderstorm,
    }

    /// <summary>
    /// Weather forced by the console or a scenario for a while, on top of the
    /// simulated weather. Set only through <c>SetWeatherCommand</c>.
    /// </summary>
    public enum WeatherOverride : byte
    {
        None,
        Clear,
        Cloudy,
        Fog,
        Rain,
        HeavyRain,
        Snow,
        Storm,
        Wind,
        Heat,
        Cold,
    }

    /// <summary>
    /// The weather over the map for the current calendar hour, at the height of
    /// the climate's station (use <see cref="TemperatureAt"/> for other
    /// heights). Advanced once per calendar hour by the weather system; every
    /// other system reads it and none writes it. Unmanaged, so it can sit in an
    /// ECS component and be read from Burst jobs. Part of the save.
    /// </summary>
    public struct WeatherState
    {
        /// <summary>Calendar hour (local time) this state is for: calendar ms / 3 600 000.</summary>
        public long HourNumber;

        /// <summary>Air temperature, °C, at the station height.</summary>
        public float Temperature;

        /// <summary>Fraction of the sky covered by cloud, 0 to 1.</summary>
        public float CloudCover;

        /// <summary>Precipitation, mm of water per hour (snow counted as melted water).</summary>
        public float PrecipitationRate;

        public PrecipitationKind PrecipitationKind;

        /// <summary>How far one can see, metres.</summary>
        public float Visibility;

        /// <summary>Mean wind 10 m above the ground, m/s.</summary>
        public float WindSpeed;

        /// <summary>Strongest gusts this hour, m/s.</summary>
        public float WindGust;

        /// <summary>Direction the wind blows from, degrees clockwise from north.</summary>
        public float WindFrom;

        /// <summary>Relative humidity, 0 to 1.</summary>
        public float Humidity;

        /// <summary>Lightning strikes over the map this hour.</summary>
        public int LightningStrikes;

        /// <summary>Snow lying on the ground at the station height, mm of water (about 10 times that in mm of fresh snow).</summary>
        public float SnowWater;

        /// <summary>How wet the ground and streets are, 0 (dry) to 1 (puddles).</summary>
        public float GroundWetness;

        /// <summary>Precipitation over roughly the last day, mm.</summary>
        public float RecentPrecipitation;

        public WeatherCondition Condition;

        /// <summary>Degrees added to every temperature by climate change (0 when it is off).</summary>
        public float Warming;

        // The day's plan, drawn at midnight.
        public long DayNumber;
        public bool DayWet;
        public bool DayStorm;
        public bool DayFog;
        public byte RainStartHour;
        public byte RainHours;
        public float DayAmount;
        public float DayTemperatureAnomaly;
        public float DayWindFactor;
        public float DayCloudBase;
        public float DayWindFrom;

        /// <summary>Forced weather, and the calendar hour it ends (exclusive).</summary>
        public WeatherOverride Override;
        public long OverrideUntilHour;

        public readonly bool IsRaining => PrecipitationRate > 0.05f && PrecipitationKind == PrecipitationKind.Rain;
        public readonly bool IsSnowing => PrecipitationRate > 0.05f && PrecipitationKind == PrecipitationKind.Snow;
        public readonly bool IsStorm => Condition == WeatherCondition.Thunderstorm;
        public readonly bool IsFoggy => Visibility < 1000f;

        /// <summary>Fresh snow depth on the ground at the station height, metres.</summary>
        public readonly float SnowDepthMetres => SnowWater * 0.01f;

        /// <summary>Air temperature at another height, from the standard lapse rate.</summary>
        public readonly float TemperatureAt(float heightMetres, float stationHeight) =>
            Temperature - (heightMetres - stationHeight) * Climate.LapseRatePerMetre;

        /// <summary>Height above which precipitation falls as snow right now, metres.</summary>
        public readonly float SnowLine(float stationHeight) => stationHeight + (Temperature - 1f) / Climate.LapseRatePerMetre;

        public override readonly string ToString() =>
            $"{Condition}, {Temperature:0.0} °C, cloud {CloudCover:P0}, {PrecipitationRate:0.0} mm/h {PrecipitationKind}, " +
            $"wind {WindSpeed:0.0} m/s from {WindFrom:0}°, visibility {Visibility:0} m";
    }
}
