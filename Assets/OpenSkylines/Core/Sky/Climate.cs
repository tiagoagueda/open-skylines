using System;

namespace OpenSkylines.Core.Sky
{
    /// <summary>
    /// A place's climate as monthly normals, the numbers a weather station
    /// publishes for a 30-year period. The weather simulation draws each day's
    /// weather around them, so a long run reproduces them. Index 0 is January.
    ///
    /// Part of the map (<see cref="ClimateCatalog.ForPlace"/> picks one from
    /// the map's latitude and longitude). Plain data, no Unity.
    /// </summary>
    [Serializable]
    public sealed class Climate
    {
        /// <summary>Where the normals come from, for the UI: "Lisboa", "Temperate, 52° N".</summary>
        public string Name = "Temperate";

        /// <summary>Height of the station the normals are for, metres. Higher ground is colder by <see cref="LapseRatePerMetre"/>.</summary>
        public float StationHeight;

        /// <summary>Mean air temperature, °C.</summary>
        public float[] MeanTemperature = new float[12];

        /// <summary>Mean daily maximum minus mean daily minimum, °C.</summary>
        public float[] DailyRange = new float[12];

        /// <summary>Precipitation, mm per month.</summary>
        public float[] Precipitation = new float[12];

        /// <summary>Mean number of days with at least 1 mm of precipitation.</summary>
        public float[] WetDays = new float[12];

        /// <summary>Mean number of days with fog (visibility under 1 km).</summary>
        public float[] FogDays = new float[12];

        /// <summary>Mean number of days with thunder.</summary>
        public float[] ThunderDays = new float[12];

        /// <summary>Mean wind speed 10 m above the ground, m/s.</summary>
        public float[] WindSpeed = new float[12];

        /// <summary>Direction the wind usually blows from, degrees clockwise from north (0 = a north wind).</summary>
        public float[] WindFrom = new float[12];

        /// <summary>How much colder the air gets per metre of height, °C (the standard atmosphere's 6.5 °C per km).</summary>
        public const float LapseRatePerMetre = 0.0065f;

        public static readonly int[] DaysInMonth = { 31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };

        /// <summary>The month's chance that a day is wet.</summary>
        public float WetDayChance(int monthIndex) => Clamp01(WetDays[monthIndex] / DaysInMonth[monthIndex]);

        /// <summary>Mean precipitation on a wet day, mm.</summary>
        public float WetDayAmount(int monthIndex) => WetDays[monthIndex] > 0.01f ? Precipitation[monthIndex] / WetDays[monthIndex] : 0f;

        public float FogDayChance(int monthIndex) => Clamp01(FogDays[monthIndex] / DaysInMonth[monthIndex]);

        /// <summary>Chance that a wet day brings thunder.</summary>
        public float ThunderChanceOnWetDay(int monthIndex) =>
            WetDays[monthIndex] > 0.01f ? Clamp01(ThunderDays[monthIndex] / WetDays[monthIndex]) : 0f;

        /// <summary>Annual mean temperature, °C.</summary>
        public float AnnualMeanTemperature
        {
            get
            {
                float sum = 0f;
                for (int i = 0; i < 12; i++)
                {
                    sum += MeanTemperature[i] * DaysInMonth[i];
                }

                return sum / 365f;
            }
        }

        public float AnnualPrecipitation
        {
            get
            {
                float sum = 0f;
                for (int i = 0; i < 12; i++)
                {
                    sum += Precipitation[i];
                }

                return sum;
            }
        }

        /// <summary>True when July is colder than January: the southern hemisphere.</summary>
        public bool Southern => MeanTemperature[6] < MeanTemperature[0];

        /// <summary>
        /// The normal of a monthly series for a day of the year (0 = 1 January),
        /// read linearly between month middles, so the seasons change smoothly.
        /// </summary>
        public static float Daily(float[] monthly, int dayOfYear)
        {
            // Middle of each month, as a day of a 365-day year.
            float day = dayOfYear % 365;
            int month = 0;
            float start = 0f;
            while (month < 11 && day >= start + DaysInMonth[month])
            {
                start += DaysInMonth[month];
                month++;
            }

            float middle = start + DaysInMonth[month] * 0.5f;
            int other;
            float span;
            if (day >= middle)
            {
                other = (month + 1) % 12;
                span = DaysInMonth[month] * 0.5f + DaysInMonth[other] * 0.5f;
                return Lerp(monthly[month], monthly[other], (day - middle) / span);
            }

            other = (month + 11) % 12;
            span = DaysInMonth[month] * 0.5f + DaysInMonth[other] * 0.5f;
            return Lerp(monthly[month], monthly[other], (middle - day) / span);
        }

        public Climate Clone()
        {
            var copy = (Climate)MemberwiseClone();
            copy.MeanTemperature = (float[])MeanTemperature.Clone();
            copy.DailyRange = (float[])DailyRange.Clone();
            copy.Precipitation = (float[])Precipitation.Clone();
            copy.WetDays = (float[])WetDays.Clone();
            copy.FogDays = (float[])FogDays.Clone();
            copy.ThunderDays = (float[])ThunderDays.Clone();
            copy.WindSpeed = (float[])WindSpeed.Clone();
            copy.WindFrom = (float[])WindFrom.Clone();
            return copy;
        }

        internal static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        internal static float Lerp(float a, float b, float t) => a + (b - a) * t;
    }
}
