using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// Which seasonal look a tree (or any asset with seasonal variants) shows
    /// on a day of the year (docs/ASSETS.md, "Seasonal looks"). The windows
    /// follow a deciduous tree in temperate Europe, not the astronomical
    /// seasons: bare from mid-November to the end of March, in blossom in
    /// April, in leaf from May, turning in October. A mild climate shortens
    /// the bare months, a cold one lengthens them
    /// (<see cref="ClimateShiftDays"/>), and each tree is a few days early or
    /// late (<see cref="StaggerDays"/>), so a park turns over a fortnight
    /// rather than all at once. Pure: the same day, climate and place give the
    /// same look on every machine.
    /// </summary>
    public static class SeasonalLooks
    {
        /// <summary>The names in asset.toml, in the order of <see cref="Season"/>: winter, spring, summer, autumn.</summary>
        public static readonly string[] Names = { "winter", "spring", "summer", "autumn" };

        /// <summary>Day of the year (from 0 on 1 January, north of the equator) each look starts on, in a climate like London's.</summary>
        public const int SpringStart = 90, SummerStart = 120, AutumnStart = 273, WinterStart = 319;

        /// <summary>A climate whose coldest month averages this or more (°C) is tropical: deciduous trees there keep their summer look.</summary>
        public const float TropicalColdestMonth = 18f;

        /// <summary>The most a climate moves the seasons, days: mild winters shorten the bare months, hard ones lengthen them.</summary>
        public const int MaxMildShift = 25, MaxColdShift = 20;

        /// <summary>The most a single tree is early or late, days.</summary>
        public const int MaxStagger = 6;

        public static string NameOf(Season season) => Names[(int)season];

        /// <summary>A season by its asset.toml name; false for an empty or unknown one.</summary>
        public static bool TryParse(string name, out Season season)
        {
            int i = name == null ? -1 : Array.IndexOf(Names, name);
            season = i < 0 ? Season.Summer : (Season)i;
            return i >= 0;
        }

        /// <summary>
        /// How many days a climate moves the seasons from <see cref="SpringStart"/>
        /// and the rest: about 2.5 days a degree of the coldest month's mean above
        /// 3 °C (London's), so Lisbon's trees are bare three weeks less and Oslo's
        /// a fortnight and more longer. Positive is milder.
        /// </summary>
        public static int ClimateShiftDays(float coldestMonthMean)
        {
            if (float.IsNaN(coldestMonthMean)) return 0;
            double shift = Math.Round((coldestMonthMean - 3.0) * 2.5, MidpointRounding.AwayFromZero);
            return (int)Math.Max(-MaxColdShift, Math.Min(MaxMildShift, shift));
        }

        /// <summary>
        /// The look on a day: <paramref name="yearFraction"/> is how far through
        /// the year it is, 0 on 1 January (half a year on south of the equator,
        /// <see cref="AnimationInputs.YearFraction"/>), <paramref name="shiftDays"/>
        /// the climate's (<see cref="ClimateShiftDays"/>), <paramref name="staggerDays"/>
        /// the tree's own (<see cref="StaggerDays"/>), and a tropical climate
        /// (<see cref="TropicalColdestMonth"/>) keeps summer all year.
        /// </summary>
        public static Season LookOn(float yearFraction, int shiftDays = 0, int staggerDays = 0, bool tropical = false)
        {
            if (tropical) return Season.Summer;
            double f = float.IsNaN(yearFraction) ? 0.5 : yearFraction - Math.Floor(yearFraction);
            double day = f * 365.0 - staggerDays;
            day -= Math.Floor(day / 365.0) * 365.0;
            // A mild climate brings spring forward and winter later, autumn by half as much.
            double spring = SpringStart - shiftDays, summer = SummerStart - shiftDays;
            double autumn = AutumnStart + shiftDays * 0.5, winter = WinterStart + shiftDays;
            if (day < spring || day >= winter) return Season.Winter;
            if (day < summer) return Season.Spring;
            return day < autumn ? Season.Summer : Season.Autumn;
        }

        /// <summary>A tree's own few days early (negative) or late, from where it stands, metres: the same tree always turns on the same day.</summary>
        public static int StaggerDays(float x, float z)
        {
            uint h = Hash((uint)(int)Math.Floor(x * 2f) * 73856093u ^ (uint)(int)Math.Floor(z * 2f) * 19349663u);
            return (int)(h % (2 * MaxStagger + 1)) - MaxStagger;
        }

        static uint Hash(uint x)
        {
            x = (x ^ 61u) ^ (x >> 16);
            x *= 9u;
            x ^= x >> 4;
            x *= 0x27d4eb2du;
            x ^= x >> 15;
            return x;
        }
    }

    /// <summary>
    /// The seasonal variants of a catalog: for each asset that has some (and
    /// each variant), the model to show in each season. A variant names its
    /// base with <c>variant_of</c> and its season with <c>season</c>
    /// (<see cref="AssetDefinition.VariantOf"/>, <see cref="AssetDefinition.Season"/>).
    /// A season with no variant shows the summer look: the base's own model,
    /// unless a variant claims summer. A variant whose base is not in the
    /// catalog, or whose season is unknown, is an asset like any other.
    /// </summary>
    public sealed class SeasonalVariants
    {
        public static readonly SeasonalVariants Empty = new SeasonalVariants();

        // Any member (the base or a variant) to the keys of its looks, by Season; a summer slot always set.
        readonly Dictionary<uint, uint[]> m_Looks = new Dictionary<uint, uint[]>();
        readonly HashSet<uint> m_Variants = new HashSet<uint>();

        /// <summary>Whether this asset (a base or a variant) has seasonal looks.</summary>
        public bool HasLooks(uint key) => m_Looks.ContainsKey(key);

        /// <summary>Whether this asset is a seasonal look of another one in the catalog (not offered in the menus).</summary>
        public bool IsVariant(uint key) => m_Variants.Contains(key);

        public int Count => m_Variants.Count;

        /// <summary>The model to show for an asset in a season: the variant for it, else the summer look; the asset itself when it has no looks.</summary>
        public uint Pick(uint key, Season look)
        {
            if (!m_Looks.TryGetValue(key, out uint[] looks)) return key;
            uint k = looks[(int)look];
            return k != 0 ? k : looks[(int)Season.Summer];
        }

        /// <summary>The asset a variant is a seasonal look of, or null when it names none, or none in the catalog, or itself.</summary>
        public static CatalogAsset BaseOf(AssetCatalog catalog, CatalogAsset variant)
        {
            string of = variant?.Definition.VariantOf;
            if (string.IsNullOrEmpty(of) || catalog == null) return null;
            string fullId = of.Contains('/') ? of : AssetDefinition.FullId(variant.Package?.Id ?? string.Empty, of);
            CatalogAsset found = catalog.Find(fullId);
            return found == null || found == variant ? null : found;
        }

        public static SeasonalVariants Build(AssetCatalog catalog)
        {
            var result = new SeasonalVariants();
            if (catalog == null) return result;
            foreach (CatalogAsset a in catalog.All)
            {
                if (!SeasonalLooks.TryParse(a.Definition.Season, out Season season)) continue;
                CatalogAsset b = BaseOf(catalog, a);
                // A variant of a variant would chain; only a base that is not one itself counts.
                if (b == null || !string.IsNullOrEmpty(b.Definition.VariantOf)) continue;
                if (!result.m_Looks.TryGetValue(b.Key, out uint[] looks))
                {
                    looks = new uint[4];
                    looks[(int)Season.Summer] = b.Key;
                    result.m_Looks[b.Key] = looks;
                }

                // The first in load order keeps a season; a later one for the same season is still not offered.
                if (looks[(int)season] == 0 || looks[(int)season] == b.Key) looks[(int)season] = a.Key;
                result.m_Looks[a.Key] = looks;
                result.m_Variants.Add(a.Key);
            }

            return result;
        }
    }
}
