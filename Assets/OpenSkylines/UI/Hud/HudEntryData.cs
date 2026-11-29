using System;
using System.Collections.Generic;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.UI
{
    /// <summary>What a HUD entry's price is for.</summary>
    public enum HudPriceUnit
    {
        /// <summary>One building or piece placed.</summary>
        Each,
        /// <summary>A kilometre of line, road or track (shown per mile in imperial units).</summary>
        PerKm,
    }

    /// <summary>
    /// What a HUD entry costs to build, as data (issue #600): an amount in
    /// cents and what it is for. <see cref="None"/> (the default) means
    /// there is no price to show: it is free, or it depends on what is drawn.
    /// </summary>
    public readonly struct HudPrice : IEquatable<HudPrice>
    {
        const double KmPerMile = 1.609344;

        public readonly long Cents;
        public readonly HudPriceUnit Unit;

        public HudPrice(long cents, HudPriceUnit unit)
        {
            Cents = cents;
            Unit = unit;
        }

        public static HudPrice None => default;
        public static HudPrice Each(long cents) => new HudPrice(cents, HudPriceUnit.Each);
        public static HudPrice PerKm(long cents) => new HudPrice(cents, HudPriceUnit.PerKm);

        public bool IsNone => Cents <= 0;

        /// <summary>The price in the player's currency and units, translated, or null for <see cref="None"/>.</summary>
        public string Text()
        {
            if (IsNone) return null;
            if (Unit == HudPriceUnit.Each) return DisplayUnits.Money(Cents / 100.0);
            // "€200,000 per 1.0 km", or per mile: the distance is written by DisplayUnits, so it follows the player's units.
            bool miles = DisplayUnits.System == UnitSystem.Imperial;
            return Translations.T("{0} per {1}", DisplayUnits.Money(Cents * (miles ? KmPerMile : 1.0) / 100.0),
                DisplayUnits.Length(miles ? KmPerMile * 1000.0 : 1000.0));
        }

        public bool Equals(HudPrice other) => Cents == other.Cents && Unit == other.Unit;
        public override bool Equals(object obj) => obj is HudPrice p && Equals(p);
        public override int GetHashCode() => Cents.GetHashCode() * 31 + (int)Unit;
        public override string ToString() => $"{Cents} {Unit}";
    }

    /// <summary>
    /// Where each toolbar group belongs in the build dock's seven categories
    /// (issues #600 and #461): <see cref="HudRegistry"/> fills an entry's
    /// category and tab from its group, unless the entry names its own.
    /// Today's toolbar still shows the groups; the ids are for the dock (#459).
    /// </summary>
    public static class HudTaxonomy
    {
        public const string Roads = "roads";
        public const string Transport = "transport";
        public const string Zones = "zones";
        public const string Utilities = "utilities";
        public const string Services = "services";
        public const string Landscape = "landscape";
        public const string More = "more";

        /// <summary>The seven categories, in the dock's order.</summary>
        public static readonly IReadOnlyList<string> Categories = new[] { Roads, Transport, Zones, Utilities, Services, Landscape, More };

        static readonly Dictionary<string, (string category, string tab)> s_Groups = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
            ["Roads"] = (Roads, "roads"),
            ["Parking"] = (Roads, "parking"),
            ["Tracks"] = (Transport, "rail"),
            ["Buses"] = (Transport, "transport"),
            ["Zoning"] = (Zones, "zones"),
            ["Planning"] = (Zones, "plan"),
            ["Electricity"] = (Utilities, "electricity"),
            ["Water"] = (Utilities, "water"),
            ["Sewage"] = (Utilities, "sewage"),
            ["Storm drains"] = (Utilities, "storm"),
            ["Gas"] = (Utilities, "gas"),
            ["Telecommunications"] = (Utilities, "telecom"),
            ["District heating"] = (Utilities, "heating"),
            ["Parallel"] = (Utilities, "parallel"),
            ["Services"] = (Services, "services"),
            ["Terrain"] = (Landscape, "terrain"),
            ["Props"] = (Landscape, "props"),
            ["Walls and canals"] = (Landscape, "waterworks"),
            ["Underground"] = (More, "underground"),
            ["Politics"] = (More, "politics"),
            ["City"] = (More, "city"),
            ["Camera"] = (More, "camera"),
            ["Plugins"] = (More, "plugins"),
        };

        /// <summary>The groups the table names.</summary>
        public static IEnumerable<string> Groups => s_Groups.Keys;

        /// <summary>The category and tab of a toolbar group; a group the table does not know (a plugin's own) goes under More, plugins.</summary>
        public static (string category, string tab) Of(string group) =>
            group != null && s_Groups.TryGetValue(group, out (string category, string tab) found) ? found : (More, "plugins");

        /// <summary>The family of a submenu row of choices that names none of its own: "roads.presets" for the Roads group's presets row.</summary>
        public static string RowFamily(string group, string row) =>
            string.IsNullOrEmpty(row) ? null : ((group ?? string.Empty) + "." + row).ToLowerInvariant().Replace(' ', '-');
    }
}
