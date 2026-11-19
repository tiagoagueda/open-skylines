using System;
using System.Globalization;

namespace OpenSkylines.Core.Setup
{
    public enum UnitSystem : byte
    {
        Metric,
        Imperial,
    }

    /// <summary>
    /// Turns metric values from the simulation into text in the player's
    /// units. The simulation is always metric; imperial is display only.
    /// </summary>
    public static class DisplayUnits
    {
        public const double MetresPerFoot = 0.3048;
        public const double MetresPerMile = 1609.344;
        public const double SquareMetresPerAcre = 4046.8564224;

        /// <summary>The player's choice; set from the settings screen.</summary>
        public static UnitSystem System { get; set; } = UnitSystem.Metric;

        static CultureInfo Culture => CultureInfo.InvariantCulture;

        /// <summary>A distance: "850 m" or "12.4 km"; "2,790 ft" or "7.7 mi".</summary>
        public static string Length(double metres, UnitSystem? system = null)
        {
            if ((system ?? System) == UnitSystem.Imperial)
            {
                double feet = metres / MetresPerFoot;
                return Math.Abs(feet) < 5280 * 0.5
                    ? feet.ToString("#,0", Culture) + " ft"
                    : (metres / MetresPerMile).ToString(Math.Abs(metres) < 100 * MetresPerMile ? "#,0.0" : "#,0", Culture) + " mi";
            }

            return Math.Abs(metres) < 1000
                ? metres.ToString("#,0", Culture) + " m"
                : (metres / 1000).ToString(Math.Abs(metres) < 100_000 ? "#,0.0" : "#,0", Culture) + " km";
        }

        /// <summary>An area: "3.2 km²" or "1.2 mi²"; small areas in hectares or acres.</summary>
        public static string Area(double squareMetres, UnitSystem? system = null)
        {
            if ((system ?? System) == UnitSystem.Imperial)
            {
                double acres = squareMetres / SquareMetresPerAcre;
                return acres < 640
                    ? acres.ToString("#,0.#", Culture) + " ac"
                    : (squareMetres / (MetresPerMile * MetresPerMile)).ToString("#,0.#", Culture) + " mi²";
            }

            return squareMetres < 1_000_000
                ? (squareMetres / 10_000).ToString("#,0.#", Culture) + " ha"
                : (squareMetres / 1_000_000).ToString("#,0.#", Culture) + " km²";
        }

        /// <summary>A volume of earth or water: "1,250 m³" or "1,635 yd³".</summary>
        public static string Volume(double cubicMetres, UnitSystem? system = null) =>
            (system ?? System) == UnitSystem.Imperial
                ? (cubicMetres / (MetresPerFoot * MetresPerFoot * MetresPerFoot * 27)).ToString("#,0", Culture) + " yd³"
                : cubicMetres.ToString("#,0", Culture) + " m³";

        /// <summary>Money, with thousands separators and no currency symbol (currency comes with the ruleset).</summary>
        public static string Money(double amount) => amount.ToString("#,0", Culture);
    }
}
