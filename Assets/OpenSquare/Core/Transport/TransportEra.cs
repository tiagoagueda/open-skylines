using OpenSquare.Core.Localization;

namespace OpenSquare.Core.Transport
{
    /// <summary>
    /// The calendar's say over transport types (issue #829): each type of a
    /// transport catalogue (car parks, depots, stops and stations, ferries,
    /// cable cars, funiculars, monorails, street lifts, helicopter services)
    /// has a <c>first_year</c>, 0 for any, and its tool is greyed before it,
    /// as a utility or service type is (docs/UI.md "Hidden, greyed or refused").
    /// </summary>
    public static class TransportEra
    {
        /// <summary>Whether a type that opens in <paramref name="firstYear"/> (0: always) can be built in <paramref name="year"/>.</summary>
        public static bool Open(int firstYear, int year) => firstYear <= 0 || year >= firstYear;

        /// <summary>Why a type cannot be built in <paramref name="year"/> (marked English), or null; a null year (no game clock) refuses nothing.</summary>
        public static string Refusal(int firstYear, int? year) =>
            year.HasValue && !Open(firstYear, year.Value) ? Translations.Mark("Not available on this date.") : null;

        /// <summary>The same for a map without water, for a type that sails (marked English), or null.</summary>
        public static string WaterRefusal(bool mapHasWater) =>
            mapHasWater ? null : Translations.Mark("This map has no water.");
    }
}
