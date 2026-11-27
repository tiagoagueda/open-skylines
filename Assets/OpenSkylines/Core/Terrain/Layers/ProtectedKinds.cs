using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Terrain.Layers
{
    /// <summary>
    /// Kinds of protected area (issue #118), as bits of one byte per cell of
    /// the protected-areas layer (<see cref="ProtectedAreaRules.LayerName"/>),
    /// so one place can be several at once (a listed old town on a flood
    /// plain). The numbers are part of the map and save formats: only add new bits.
    /// </summary>
    [Flags]
    public enum ProtectedKind : byte
    {
        None = 0,

        /// <summary>A listed building, monument or historic district: its fabric must not be replaced.</summary>
        Heritage = 1,

        /// <summary>A nature reserve, national or natural park: nothing is built.</summary>
        Nature = 2,

        /// <summary>Land the river floods: no homes and no public buildings.</summary>
        FloodPlain = 4,
    }

    /// <summary>What a placement asks to put on protected land.</summary>
    public enum ProtectedBuilding : byte
    {
        /// <summary>A public service building (school, hospital, fire station...).</summary>
        PublicService = 0,

        /// <summary>A utility facility (pumping station, substation, plant...).</summary>
        Utility = 1,

        /// <summary>A transport facility other than a stop: car park, depot.</summary>
        Transport = 2,

        /// <summary>A stop beside a road or track: allowed everywhere.</summary>
        Stop = 3,
    }

    /// <summary>
    /// The rules of protected areas, without the map: which zones and
    /// buildings each kind refuses, with the reason shown to the player, and
    /// how OpenStreetMap tags map to kinds. Politics and permits (building in a
    /// protected area by exception) come later; for now the rules are plain refusals.
    /// </summary>
    public static class ProtectedAreaRules
    {
        /// <summary>Name of the protected-areas layer in a map.</summary>
        public const string LayerName = "protected";

        /// <summary>Cells are this many terrain cells wide (16 m on the default 8 m grid), like the land-use plan.</summary>
        public const int CellFactor = 2;

        /// <summary>Every kind, in the order the legend and the console list them.</summary>
        public static readonly ProtectedKind[] Kinds = { ProtectedKind.Heritage, ProtectedKind.Nature, ProtectedKind.FloodPlain };

        /// <summary>The English name of a kind (translate with Translations.T when shown).</summary>
        public static string Label(ProtectedKind kind) => kind switch
        {
            ProtectedKind.Heritage => Translations.Mark("Heritage"),
            ProtectedKind.Nature => Translations.Mark("Nature reserve"),
            ProtectedKind.FloodPlain => Translations.Mark("Flood plain"),
            _ => Translations.Mark("Not protected"),
        };

        /// <summary>A kind from its console name (heritage, nature, flood), or None.</summary>
        public static ProtectedKind Parse(string name)
        {
            switch ((name ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "heritage": return ProtectedKind.Heritage;
                case "nature": return ProtectedKind.Nature;
                case "flood": case "floodplain": case "flood_plain": return ProtectedKind.FloodPlain;
                default: return ProtectedKind.None;
            }
        }

        /// <summary>Whether a zone of a ruleset group (residential, commercial, mixed...) houses people.</summary>
        public static bool IsHousing(string zoneGroup) =>
            string.Equals(zoneGroup, "residential", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(zoneGroup, "mixed", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Why a zone of this group may not be painted on land of these kinds
        /// (English, marked for translation), or null when it may. Nature and
        /// heritage take no zoning at all (new growth would replace what is
        /// protected); a flood plain takes no zone that houses people.
        /// </summary>
        public static string ZoneRefusal(ProtectedKind kinds, string zoneGroup)
        {
            if ((kinds & ProtectedKind.Nature) != 0) return Translations.Mark("Protected nature: nothing may be built here.");
            if ((kinds & ProtectedKind.Heritage) != 0) return Translations.Mark("Protected heritage: no new development here.");
            if ((kinds & ProtectedKind.FloodPlain) != 0 && IsHousing(zoneGroup)) return Translations.Mark("Flood plain: no homes here.");
            return null;
        }

        /// <summary>
        /// Why a building may not be put on land of these kinds (English,
        /// marked for translation), or null when it may. Nature takes nothing
        /// but stops; heritage takes public buildings and stops; a flood plain
        /// takes everything but public buildings.
        /// </summary>
        public static string BuildingRefusal(ProtectedKind kinds, ProtectedBuilding building)
        {
            if (building == ProtectedBuilding.Stop) return null;
            if ((kinds & ProtectedKind.Nature) != 0) return Translations.Mark("Protected nature: nothing may be built here.");
            if ((kinds & ProtectedKind.Heritage) != 0 && building != ProtectedBuilding.PublicService)
                return Translations.Mark("Protected heritage: only public buildings may go here.");
            if ((kinds & ProtectedKind.FloodPlain) != 0 && building == ProtectedBuilding.PublicService)
                return Translations.Mark("Flood plain: no public buildings here.");
            return null;
        }

        /// <summary>
        /// The kinds an OpenStreetMap area's tags make protected: protected
        /// areas and parks (boundary=protected_area, national_park,
        /// leisure=nature_reserve; protect_class 21-29, cultural assets, is
        /// heritage), anything tagged heritage=*, and flood zones
        /// (flood_prone=yes, hazard=flood).
        /// </summary>
        public static ProtectedKind Classify(IReadOnlyDictionary<string, string> tags)
        {
            string Tag(string k) => tags.TryGetValue(k, out string v) ? v : null;

            var kinds = ProtectedKind.None;
            string boundary = Tag("boundary");
            if (boundary == "protected_area")
            {
                kinds |= int.TryParse(Tag("protect_class"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int cls) && cls >= 21 && cls <= 29 ? ProtectedKind.Heritage : ProtectedKind.Nature;
            }

            if (boundary == "national_park" || Tag("leisure") == "nature_reserve") kinds |= ProtectedKind.Nature;
            if (!string.IsNullOrEmpty(Tag("heritage")) && Tag("heritage") != "no") kinds |= ProtectedKind.Heritage;
            if (Tag("flood_prone") == "yes" || (Tag("hazard") ?? string.Empty).Contains("flood")) kinds |= ProtectedKind.FloodPlain;
            return kinds;
        }
    }
}
