using System;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>The building traditions generated buildings are drawn in (<see cref="BuildingStyles"/>).</summary>
    public enum BuildingRegion : byte
    {
        /// <summary>The neutral look, for invented maps and places the table does not know.</summary>
        Generic = 0,
        /// <summary>Portugal and Spain: lime-washed and coloured render, terracotta hipped roofs.</summary>
        Iberian = 1,
        /// <summary>The Netherlands, Belgium, Luxembourg: brick, gables to the street, big windows.</summary>
        LowCountries = 2,
        /// <summary>Britain and Ireland: red and yellow brick, white stucco, slate.</summary>
        British = 3,
        /// <summary>Scandinavia, Finland, Iceland: painted timber in Falu red and ochre, dark roofs.</summary>
        Nordic = 4,
        /// <summary>France, Germany, the Alps and the east: pastel render, red-brown tiles.</summary>
        CentralEurope = 5,
        /// <summary>Italy, Greece, the Adriatic, Turkey: ochre and sienna, low terracotta roofs, white flat roofs later.</summary>
        Mediterranean = 6,
        /// <summary>The United States and Canada: painted siding, front gables, asphalt shingles.</summary>
        NorthAmerica = 7,
    }

    /// <summary>How a style draws the pitched roof the generator gave a building (<see cref="RoofKind.Gable"/>).</summary>
    public enum StyleRoof : byte
    {
        /// <summary>As built: the ridge along the street.</summary>
        AlongStreet = 0,
        /// <summary>The ridge runs back from the street, so a gable faces it (canal houses, American front gables).</summary>
        GableToStreet = 1,
        /// <summary>Four slopes, no gables (Lisbon, Italy, 1930s British semis).</summary>
        Hipped = 2,
        /// <summary>No pitch: a flat roof behind a parapet inside the same height.</summary>
        Flat = 3,
    }

    /// <summary>
    /// One period of a regional style: which of the region's wall colours
    /// buildings put up then use, how their pitched roofs are drawn and how
    /// tall their windows are. A building takes the era its build year falls
    /// in, compared like an asset's <c>available</c> and <c>discontinued</c>
    /// dates (<see cref="AssetAvailability"/>): from <see cref="From"/>
    /// (inclusive) until <see cref="Until"/> (exclusive), either open.
    /// </summary>
    public sealed class BuildingStyleEra
    {
        public string Id;
        public AssetDate? From;
        public AssetDate? Until;

        /// <summary>Indices into the style's <see cref="BuildingStyle.Walls"/> that this era's buildings are painted in.</summary>
        public int[] Walls;

        public StyleRoof PitchedRoof;

        /// <summary>Share of the building's roof height the pitch rises (the roof never rises above the generated height).</summary>
        public float RoofRise = 1f;

        /// <summary>The window band, as shares of the storey height: from the sill to the head.</summary>
        public float WindowSill = 0.3f, WindowHead = 0.75f;

        /// <summary>Whether a building put up in <paramref name="year"/> belongs to this era.</summary>
        public bool Covers(int year)
        {
            if (year < AssetDate.MinYear || year > AssetDate.MaxYear) return From == null && Until == null;
            var built = new AssetDate(year);
            if (From.HasValue && AssetDate.CompareShared(built, From.Value) < 0) return false;
            if (Until.HasValue && AssetDate.CompareShared(built, Until.Value) >= 0) return false;
            return true;
        }
    }

    /// <summary>
    /// A region's way of building: its <see cref="WallCount"/> wall colours
    /// (0xRRGGBB, the six wall materials of the building mesh), its tile and
    /// flat roof colours, and its eras in date order.
    /// </summary>
    public sealed class BuildingStyle
    {
        public const int WallCount = 6;

        public BuildingRegion Region;
        public string Id;
        public uint[] Walls;
        public uint TileRoof;
        public uint FlatRoof;
        public BuildingStyleEra[] Eras;

        /// <summary>The era of a building put up in <paramref name="year"/>: the first that covers it, else the nearest end.</summary>
        public BuildingStyleEra EraFor(int year)
        {
            foreach (BuildingStyleEra era in Eras)
            {
                if (era.Covers(year)) return era;
            }

            // Before the first era or after the last (gaps are a table mistake): the nearest one.
            BuildingStyleEra first = Eras[0];
            return first.From.HasValue && year < first.From.Value.Year ? first : Eras[Eras.Length - 1];
        }

        /// <summary>Which of the six wall colours a building with this seed, put up in that year, is painted.</summary>
        public int WallFor(uint styleSeed, int year)
        {
            int[] walls = EraFor(year).Walls;
            return walls[(int)(styleSeed % (uint)walls.Length)];
        }
    }

    /// <summary>
    /// Regional building styles, so a Lisbon street looks unlike an Amsterdam
    /// one. The region comes from the map's place (a real map's centre) and,
    /// on invented maps, from the ruleset's country; the era from the year the
    /// building went up (<c>Building.BuiltYear</c>). Presentation only:
    /// the simulation's building (floors, roof kind, height) never changes;
    /// a style only colours it and redraws its pitched roof within the same
    /// height. See docs/design/LAND.md "Regional styles".
    /// </summary>
    public static class BuildingStyles
    {
        /// <summary>The ruleset's country (ISO 3166, "PT"), set when a ruleset is activated; empty for a generic one.</summary>
        public static string RulesetCountry { get; set; } = string.Empty;

        static AssetDate Y(int year) => new AssetDate(year);

        static BuildingStyleEra Era(string id, int from, int until, int[] walls, StyleRoof roof, float rise, float sill, float head) => new BuildingStyleEra
        {
            Id = id,
            From = from > 0 ? Y(from) : (AssetDate?)null,
            Until = until > 0 ? Y(until) : (AssetDate?)null,
            Walls = walls,
            PitchedRoof = roof,
            RoofRise = rise,
            WindowSill = sill,
            WindowHead = head,
        };

        static readonly BuildingStyle[] s_Styles =
        {
            new BuildingStyle
            {
                // The look the game always had.
                Region = BuildingRegion.Generic, Id = "generic",
                Walls = new uint[] { 0xF2F0E6, 0xEDDBB3, 0xDBB373, 0xCC8566, 0xC7C9CC, 0xB8CCDB },
                TileRoof = 0xA84733, FlatRoof = 0x73757A,
                Eras = new[] { Era("any", 0, 0, new[] { 0, 1, 2, 3, 4, 5 }, StyleRoof.AlongStreet, 1f, 0.3f, 0.75f) },
            },
            new BuildingStyle
            {
                // Lime white, Pombaline ochre, salmon, azulejo blue, pale green, cream; terracotta.
                Region = BuildingRegion.Iberian, Id = "iberian",
                Walls = new uint[] { 0xF4F1EA, 0xE3B85A, 0xE3A493, 0x8FB0CF, 0xA9C3A1, 0xEDE3CC },
                TileRoof = 0xC0643A, FlatRoof = 0xB5B2AA,
                Eras = new[]
                {
                    Era("traditional", 0, 1930, new[] { 1, 2, 3, 4, 0 }, StyleRoof.Hipped, 0.7f, 0.18f, 0.82f),
                    Era("mid-century", 1930, 1975, new[] { 5, 0, 1 }, StyleRoof.AlongStreet, 0.8f, 0.25f, 0.75f),
                    Era("modern", 1975, 0, new[] { 0, 5, 0, 2 }, StyleRoof.Hipped, 0.6f, 0.28f, 0.8f),
                },
            },
            new BuildingStyle
            {
                // Red-brown, dark brown and ochre brick, painted brick, white render, grey brick; anthracite tiles.
                Region = BuildingRegion.LowCountries, Id = "low-countries",
                Walls = new uint[] { 0x8E4A36, 0x6B3A2C, 0xB07A4E, 0xA35B3F, 0xECEAE4, 0x8C8580 },
                TileRoof = 0x4A4A4E, FlatRoof = 0x6E6E70,
                Eras = new[]
                {
                    Era("canal-house", 0, 1900, new[] { 0, 1, 2, 3 }, StyleRoof.GableToStreet, 1f, 0.2f, 0.82f),
                    Era("interwar", 1900, 1970, new[] { 0, 3, 2 }, StyleRoof.AlongStreet, 1f, 0.25f, 0.78f),
                    Era("modern", 1970, 0, new[] { 4, 5, 0, 1 }, StyleRoof.GableToStreet, 1f, 0.15f, 0.85f),
                },
            },
            new BuildingStyle
            {
                // Red brick, London stock, white stucco, brown brick, grey render, Irish pastel; slate.
                Region = BuildingRegion.British, Id = "british",
                Walls = new uint[] { 0x9C4A34, 0xC9AE7A, 0xEFEDE6, 0x7E4A36, 0xA8A6A0, 0xD9B8A0 },
                TileRoof = 0x4F5560, FlatRoof = 0x6A6C70,
                Eras = new[]
                {
                    Era("victorian", 0, 1919, new[] { 0, 1, 2, 3 }, StyleRoof.AlongStreet, 1f, 0.2f, 0.8f),
                    Era("interwar", 1919, 1970, new[] { 0, 3, 5, 4 }, StyleRoof.Hipped, 0.85f, 0.25f, 0.7f),
                    Era("modern", 1970, 0, new[] { 0, 1, 4 }, StyleRoof.AlongStreet, 0.9f, 0.28f, 0.72f),
                },
            },
            new BuildingStyle
            {
                // Falu red, ochre, white, pale blue, sage, grey; black roofs.
                Region = BuildingRegion.Nordic, Id = "nordic",
                Walls = new uint[] { 0x8B2E22, 0xD9A441, 0xEEEDE8, 0xA9C1D4, 0x9CB08F, 0xCCCAC4 },
                TileRoof = 0x3C3D40, FlatRoof = 0x5E5F62,
                Eras = new[]
                {
                    Era("timber", 0, 1950, new[] { 0, 1, 2, 3, 4 }, StyleRoof.AlongStreet, 1f, 0.28f, 0.72f),
                    Era("modern", 1950, 0, new[] { 2, 5, 3, 0 }, StyleRoof.AlongStreet, 0.8f, 0.25f, 0.8f),
                },
            },
            new BuildingStyle
            {
                // Cream, pale yellow, pastel green, salmon, white, grey render; red-brown tiles.
                Region = BuildingRegion.CentralEurope, Id = "central-europe",
                Walls = new uint[] { 0xE9E2CF, 0xE6D38E, 0xC2CFAE, 0xE0B3A0, 0xEFEEEA, 0xB9B8B4 },
                TileRoof = 0x9A4632, FlatRoof = 0x6B6D70,
                Eras = new[]
                {
                    Era("historic", 0, 1918, new[] { 0, 1, 2, 3 }, StyleRoof.AlongStreet, 1f, 0.25f, 0.78f),
                    Era("post-war", 1918, 1990, new[] { 4, 5, 0 }, StyleRoof.AlongStreet, 0.9f, 0.3f, 0.72f),
                    Era("modern", 1990, 0, new[] { 4, 5, 1, 2 }, StyleRoof.AlongStreet, 0.8f, 0.25f, 0.8f),
                },
            },
            new BuildingStyle
            {
                // Ochre, sienna, cream, terracotta pink, white, pale yellow; terracotta, light flat roofs.
                Region = BuildingRegion.Mediterranean, Id = "mediterranean",
                Walls = new uint[] { 0xD9A35C, 0xB86B45, 0xE8DCC0, 0xD69A7E, 0xF3F1EC, 0xE8CF8E },
                TileRoof = 0xB85E3A, FlatRoof = 0xC9C3B5,
                Eras = new[]
                {
                    Era("historic", 0, 1945, new[] { 0, 1, 2, 3, 5 }, StyleRoof.Hipped, 0.6f, 0.2f, 0.8f),
                    Era("modern", 1945, 0, new[] { 4, 2, 5 }, StyleRoof.Flat, 0f, 0.3f, 0.75f),
                },
            },
            new BuildingStyle
            {
                // White, pale blue, sage, butter siding, grey, red brick; asphalt shingles.
                Region = BuildingRegion.NorthAmerica, Id = "north-america",
                Walls = new uint[] { 0xF0EFEA, 0xA7BACB, 0xB5BFA4, 0xE9D9A6, 0xA5A7A8, 0x9A4B38 },
                TileRoof = 0x54575C, FlatRoof = 0x707275,
                Eras = new[]
                {
                    Era("front-gable", 0, 1940, new[] { 0, 1, 2, 3, 5 }, StyleRoof.GableToStreet, 1f, 0.25f, 0.75f),
                    Era("suburban", 1940, 0, new[] { 0, 4, 3, 1 }, StyleRoof.AlongStreet, 0.7f, 0.3f, 0.7f),
                },
            },
        };

        public static int Count => s_Styles.Length;

        /// <summary>The style of a region (the generic one for an unknown value).</summary>
        public static BuildingStyle For(BuildingRegion region)
        {
            foreach (BuildingStyle s in s_Styles)
            {
                if (s.Region == region) return s;
            }

            return s_Styles[0];
        }

        /// <summary>The style with that id ("iberian"), or null.</summary>
        public static BuildingStyle ById(string id)
        {
            foreach (BuildingStyle s in s_Styles)
            {
                if (string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) return s;
            }

            return null;
        }

        /// <summary>The region of a country (ISO 3166 alpha-2, any case); generic for an unknown or empty code.</summary>
        public static BuildingRegion RegionOfCountry(string country)
        {
            switch (country?.Trim().ToUpperInvariant())
            {
                case "PT": case "ES": case "AD": case "GI":
                    return BuildingRegion.Iberian;
                case "NL": case "BE": case "LU":
                    return BuildingRegion.LowCountries;
                case "GB": case "UK": case "IE": case "IM": case "JE": case "GG":
                    return BuildingRegion.British;
                case "NO": case "SE": case "DK": case "FI": case "IS": case "FO": case "AX": case "GL":
                    return BuildingRegion.Nordic;
                case "IT": case "GR": case "MT": case "CY": case "HR": case "AL": case "ME": case "MK": case "TR": case "SM": case "VA": case "MC":
                    return BuildingRegion.Mediterranean;
                case "US": case "CA":
                    return BuildingRegion.NorthAmerica;
                case "FR": case "DE": case "AT": case "CH": case "LI": case "CZ": case "SK": case "PL": case "HU": case "SI":
                case "EE": case "LV": case "LT": case "RO": case "BG": case "RS": case "BA": case "XK": case "UA": case "BY": case "MD":
                    return BuildingRegion.CentralEurope;
                default:
                    return BuildingRegion.Generic;
            }
        }

        /// <summary>
        /// The region of a place, by latitude and longitude: the Low Countries
        /// from a box of their own (the time zone table folds them into CET),
        /// everywhere else from the place's time zone (<see cref="TimeZones.IdForPlace"/>).
        /// Borders are approximate, like the zone table's.
        /// </summary>
        public static BuildingRegion RegionAt(double latitude, double longitude)
        {
            if (double.IsNaN(latitude) || double.IsNaN(longitude)) return BuildingRegion.Generic;
            if (latitude >= 50.7 && latitude <= 53.6 && longitude >= 2.55 && longitude <= 7.2) return BuildingRegion.LowCountries;
            return RegionOfZone(TimeZones.IdForPlace(latitude, longitude));
        }

        /// <summary>The region of a time zone name from <see cref="TimeZones"/>.</summary>
        public static BuildingRegion RegionOfZone(string zoneId)
        {
            switch (zoneId)
            {
                case "Europe/Lisbon": case "Atlantic/Azores": case "Atlantic/Madeira": case "Europe/Madrid": case "Atlantic/Canary": case "WET":
                    return BuildingRegion.Iberian;
                case "Europe/London": case "Europe/Dublin":
                    return BuildingRegion.British;
                case "Europe/Oslo": case "Europe/Stockholm": case "Europe/Copenhagen": case "Europe/Helsinki":
                case "Atlantic/Reykjavik": case "Atlantic/Faroe": case "Arctic/Longyearbyen":
                    return BuildingRegion.Nordic;
                case "Europe/Rome": case "Europe/Athens": case "Asia/Nicosia": case "Europe/Tirane": case "Europe/Skopje": case "Europe/Istanbul":
                    return BuildingRegion.Mediterranean;
                case "Europe/Paris": case "Europe/Berlin": case "Europe/Warsaw": case "CET": case "EET":
                case "Europe/Tallinn": case "Europe/Riga": case "Europe/Vilnius": case "Europe/Kaliningrad": case "Europe/Minsk":
                case "Europe/Kyiv": case "Europe/Chisinau": case "Europe/Bucharest": case "Europe/Sofia":
                    return BuildingRegion.CentralEurope;
                default:
                    return zoneId != null && zoneId.StartsWith("America/", StringComparison.Ordinal) ? BuildingRegion.NorthAmerica : BuildingRegion.Generic;
            }
        }

        /// <summary>
        /// The region a map builds in: a real map's place decides; an invented
        /// map (no place) takes its ruleset's country; with neither, generic.
        /// </summary>
        public static BuildingRegion RegionFor(bool geographic, double latitude, double longitude, string rulesetCountry)
        {
            if (geographic)
            {
                BuildingRegion here = RegionAt(latitude, longitude);
                if (here != BuildingRegion.Generic) return here;
            }

            return RegionOfCountry(rulesetCountry);
        }

        /// <summary>The year to style a building by: the year it went up, or <paramref name="fallbackYear"/> (the game's start) when unknown.</summary>
        public static int StyleYear(int builtYear, int fallbackYear) => builtYear > 0 ? builtYear : fallbackYear;

        /// <summary>A 0xRRGGBB colour as red, green and blue from 0 to 1.</summary>
        public static (float r, float g, float b) Rgb(uint rgb) =>
            (((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
    }
}
