using System;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Setup
{
    public enum UnitSystem : byte
    {
        Metric,
        Imperial,
    }

    /// <summary>
    /// Turns metric values from the simulation into text in the player's
    /// units and language. The simulation is always metric; imperial is
    /// display only. Numbers follow the language's style (decimal comma in
    /// pt-PT); unit symbols are translatable in the "unit" context, so a
    /// language that writes "км" or "{0}m" can.
    /// </summary>
    public static class DisplayUnits
    {
        public const double MetresPerFoot = 0.3048;
        public const double MetresPerMile = 1609.344;
        public const double SquareMetresPerAcre = 4046.8564224;
        public const double KilometresPerHourPerMph = 1.609344;

        /// <summary>The player's choice; set from the settings screen.</summary>
        public static UnitSystem System { get; set; } = UnitSystem.Metric;

        /// <summary>Context for unit symbols in translation files.</summary>
        public const string UnitContext = "unit";

        static string Unit([Localised(UnitContext)] string englishFormat, double value, string numberFormat) =>
            Translations.TC(UnitContext, englishFormat, value.ToString(numberFormat, Translations.Culture));

        /// <summary>A distance: "850 m" or "12.4 km"; "2,790 ft" or "7.7 mi".</summary>
        public static string Length(double metres, UnitSystem? system = null)
        {
            if ((system ?? System) == UnitSystem.Imperial)
            {
                double feet = metres / MetresPerFoot;
                return Math.Abs(feet) < 5280 * 0.5
                    ? Unit("{0} ft", feet, "#,0")
                    : Unit("{0} mi", metres / MetresPerMile, Math.Abs(metres) < 100 * MetresPerMile ? "#,0.0" : "#,0");
            }

            return Math.Abs(metres) < 1000
                ? Unit("{0} m", metres, "#,0")
                : Unit("{0} km", metres / 1000, Math.Abs(metres) < 100_000 ? "#,0.0" : "#,0");
        }

        /// <summary>A height or short length, never switching to km or miles: "100 m", "328 ft".</summary>
        public static string Height(double metres, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? Unit("{0} ft", metres / MetresPerFoot, "#,0")
                : Unit("{0} m", metres, Math.Abs(metres) < 10 ? "#,0.#" : "#,0");

        /// <summary>The width of a lane or strip, to the centimetre: "3.25 m", "10.7 ft".</summary>
        public static string StripWidth(double metres, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? Unit("{0} ft", metres / MetresPerFoot, "#,0.0")
                : Unit("{0} m", metres, "#,0.##");

        /// <summary>An area: "3.2 km²" or "1.2 mi²"; small areas in hectares or acres.</summary>
        public static string Area(double squareMetres, UnitSystem? system = null)
        {
            if ((system ?? System) == UnitSystem.Imperial)
            {
                double acres = squareMetres / SquareMetresPerAcre;
                return acres < 640
                    ? Unit("{0} ac", acres, "#,0.#")
                    : Unit("{0} mi²", squareMetres / (MetresPerMile * MetresPerMile), "#,0.#");
            }

            return squareMetres < 1_000_000
                ? Unit("{0} ha", squareMetres / 10_000, "#,0.#")
                : Unit("{0} km²", squareMetres / 1_000_000, "#,0.#");
        }

        /// <summary>A volume of earth or water: "1,250 m³" or "1,635 yd³".</summary>
        public static string Volume(double cubicMetres, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? Unit("{0} yd³", cubicMetres / (MetresPerFoot * MetresPerFoot * MetresPerFoot * 27), "#,0")
                : Unit("{0} m³", cubicMetres, "#,0");

        /// <summary>A speed: "50 km/h" or "31 mph".</summary>
        public static string Speed(double kilometresPerHour, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? Unit("{0} mph", kilometresPerHour / KilometresPerHourPerMph, "#,0")
                : Unit("{0} km/h", kilometresPerHour, "#,0");

        /// <summary>A temperature: "18 °C" or "64 °F".</summary>
        public static string Temperature(double celsius, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? Unit("{0} °F", celsius * 9 / 5 + 32, "#,0")
                : Unit("{0} °C", celsius, "#,0");

        /// <summary>A difference of temperature, signed, to a tenth: "+2.5 °C" or "+4.5 °F".</summary>
        public static string TemperatureRise(double celsiusDegrees, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? Unit("{0} °F", celsiusDegrees * 9 / 5, "+#,0.#;-#,0.#;0")
                : Unit("{0} °C", celsiusDegrees, "+#,0.#;-#,0.#;0");

        /// <summary>Money, with the language's thousands separators and no currency symbol (currency comes with the ruleset).</summary>
        public static string Money(double amount) => amount.ToString("#,0", Translations.Culture);

        /// <summary>A plain number in the language's style: "12,345" or "12 345".</summary>
        public static string Number(double value, string format = "#,0") => value.ToString(format, Translations.Culture);

        /// <summary>A count of things (residents, households), in the language's style.</summary>
        public static string Count(long count) => Number(count);

        /// <summary>A share in tenths of a percent: "6.5%".</summary>
        public static string Permille(int permille) => Unit("{0}%", permille / 10.0, "0.#");
    }
}
