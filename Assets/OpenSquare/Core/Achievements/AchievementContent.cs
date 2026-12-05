using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Calendar;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;

namespace OpenSquare.Core.Achievements
{
    /// <summary>What an achievement can unlock.</summary>
    public enum UnlockKind : byte
    {
        /// <summary>A package asset, by full id ("package/asset"): a building, prop, tree or vehicle.</summary>
        Asset,

        /// <summary>A feature id, as scenarios lock them ("transport.metro", "tool.terraform"; docs/RULESETS.md "Features").</summary>
        Feature,
    }

    /// <summary>
    /// One thing an achievement unlocks, written <c>"asset:package/asset"</c>
    /// or <c>"feature:transport.metro"</c> in its <c>unlocks</c> list.
    /// </summary>
    public readonly struct ContentUnlock : IEquatable<ContentUnlock>
    {
        public const string AssetPrefix = "asset:";
        public const string FeaturePrefix = "feature:";

        static readonly Regex s_Asset = new Regex("^[a-z0-9][a-z0-9._-]*/[a-z0-9][a-z0-9._-]*$", RegexOptions.CultureInvariant);
        static readonly Regex s_Feature = new Regex("^[a-z0-9_-]+(\\.[a-z0-9_-]+)+$", RegexOptions.CultureInvariant);

        public readonly UnlockKind Kind;

        /// <summary>The asset's full id or the feature id.</summary>
        public readonly string Id;

        public ContentUnlock(UnlockKind kind, string id)
        {
            Kind = kind;
            Id = id;
        }

        public static ContentUnlock Asset(string fullId) => new ContentUnlock(UnlockKind.Asset, fullId);

        public static ContentUnlock Feature(string id) => new ContentUnlock(UnlockKind.Feature, id);

        /// <summary>Reads <c>"asset:package/asset"</c> or <c>"feature:family.id"</c>; throws <see cref="FormatException"/> otherwise.</summary>
        public static ContentUnlock Parse(string text)
        {
            text = text?.Trim() ?? string.Empty;
            if (text.StartsWith(AssetPrefix, StringComparison.Ordinal))
            {
                string id = text.Substring(AssetPrefix.Length);
                if (!s_Asset.IsMatch(id))
                {
                    throw new FormatException($"\"{text}\": an asset is its full id, such as \"asset:core.europe-vehicles/metro-car\"");
                }

                return Asset(id);
            }

            if (text.StartsWith(FeaturePrefix, StringComparison.Ordinal))
            {
                string id = text.Substring(FeaturePrefix.Length);
                if (!s_Feature.IsMatch(id))
                {
                    throw new FormatException($"\"{text}\": a feature is a family and an id, such as \"feature:transport.metro\"");
                }

                return Feature(id);
            }

            throw new FormatException($"\"{text}\" must start with \"asset:\" or \"feature:\"");
        }

        public override string ToString() => (Kind == UnlockKind.Asset ? AssetPrefix : FeaturePrefix) + Id;

        public bool Equals(ContentUnlock other) => Kind == other.Kind && string.Equals(Id, other.Id, StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is ContentUnlock u && Equals(u);
        public override int GetHashCode() => (int)Kind * 397 ^ (Id != null ? StringComparer.Ordinal.GetHashCode(Id) : 0);
    }

    /// <summary>
    /// The content achievements gate in one game. An asset or feature that
    /// some achievement of the catalog unlocks is locked until the game has
    /// one of those achievements; everything no achievement names is not
    /// gated. Which achievements a game has is part of its setup
    /// (<see cref="GameSetup.Achievements"/>: the player's profile when the
    /// game started, plus those earned in it), so it is saved with the game
    /// and every machine gates alike. See docs/ACHIEVEMENTS.md "Unlocks".
    /// </summary>
    public sealed class AchievementContent
    {
        public static readonly AchievementContent Empty = new AchievementContent(AchievementCatalog.Empty, Array.Empty<string>());

        readonly Dictionary<ContentUnlock, List<Achievement>> m_Gated = new Dictionary<ContentUnlock, List<Achievement>>();
        readonly HashSet<string> m_Have;

        public AchievementContent(AchievementCatalog catalog, IEnumerable<string> achievements)
        {
            m_Have = new HashSet<string>(achievements ?? Array.Empty<string>(), StringComparer.Ordinal);
            foreach (Achievement a in (catalog ?? AchievementCatalog.Empty).All)
            {
                foreach (ContentUnlock u in a.Unlocks)
                {
                    if (!m_Gated.TryGetValue(u, out List<Achievement> by))
                    {
                        m_Gated[u] = by = new List<Achievement>();
                    }

                    by.Add(a);
                }
            }
        }

        /// <summary>Whether the game has this achievement (its unlocks apply).</summary>
        public bool Has(string achievementFullId) => achievementFullId != null && m_Have.Contains(achievementFullId);

        /// <summary>Every asset and feature some achievement unlocks.</summary>
        public IEnumerable<ContentUnlock> Gated => m_Gated.Keys;

        /// <summary>The achievements that unlock it, in catalog order; empty when nothing gates it.</summary>
        public IReadOnlyList<Achievement> UnlockedBy(ContentUnlock unlock) =>
            unlock.Id != null && m_Gated.TryGetValue(unlock, out List<Achievement> by) ? by : (IReadOnlyList<Achievement>)Array.Empty<Achievement>();

        /// <summary>True when an achievement gates it and the game has none of those.</summary>
        public bool IsLocked(ContentUnlock unlock)
        {
            if (unlock.Id == null || !m_Gated.TryGetValue(unlock, out List<Achievement> by))
            {
                return false;
            }

            foreach (Achievement a in by)
            {
                if (m_Have.Contains(a.FullId))
                {
                    return false;
                }
            }

            return true;
        }

        public bool IsAssetLocked(string assetFullId) => IsLocked(ContentUnlock.Asset(assetFullId));

        public bool IsFeatureLocked(string featureId) => IsLocked(ContentUnlock.Feature(featureId));

        static AchievementContent s_Current = Empty;
        static AchievementCatalog s_CurrentCatalog;
        static string[] s_CurrentHave;

        /// <summary>
        /// The running game's: <see cref="AchievementCatalog.Current"/> with
        /// <see cref="GameSetup.Current"/>'s achievements. Rebuilt when either
        /// is replaced (a game starts or loads, an achievement is earned).
        /// </summary>
        public static AchievementContent Current
        {
            get
            {
                AchievementCatalog catalog = AchievementCatalog.Current;
                string[] have = GameSetup.Current?.Achievements;
                if (!ReferenceEquals(catalog, s_CurrentCatalog) || !ReferenceEquals(have, s_CurrentHave))
                {
                    s_Current = catalog == null || catalog.Count == 0 ? Empty : new AchievementContent(catalog, have);
                    s_CurrentCatalog = catalog;
                    s_CurrentHave = have;
                }

                return s_Current;
            }
        }

        /// <summary>
        /// <paramref name="have"/> with <paramref name="add"/>, without
        /// repeats, in ordinal order, as a new array (so <see cref="Current"/>
        /// sees the change). Returns <paramref name="have"/> itself when nothing is new.
        /// </summary>
        public static string[] With(string[] have, IEnumerable<string> add)
        {
            have ??= Array.Empty<string>();
            var set = new SortedSet<string>(have, StringComparer.Ordinal);
            int before = set.Count;
            foreach (string id in add ?? Array.Empty<string>())
            {
                if (!string.IsNullOrEmpty(id))
                {
                    set.Add(id);
                }
            }

            return set.Count == before && have.Length == before ? have : set.ToArray();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Current = Empty;
            s_CurrentCatalog = null;
            s_CurrentHave = null;
        }
    }

    /// <summary>
    /// The calendar rule (<see cref="IAssetDateRule"/>) that keeps an asset an
    /// achievement unlocks out of the pickers, zoned growth and vehicle
    /// purchases until the game has that achievement. Once unlocked, the
    /// asset's own dates decide as usual. Judges from the game's setup and
    /// catalog only, so every machine decides alike.
    /// </summary>
    public sealed class AchievementAssetRule : IAssetDateRule
    {
        public static readonly AchievementAssetRule Instance = new AchievementAssetRule();

        AchievementAssetRule()
        {
        }

        public AssetDateVerdict Judge(CatalogAsset asset, CalendarDate today) =>
            asset != null && AchievementContent.Current.IsAssetLocked(asset.FullId) ? AssetDateVerdict.Deny : AssetDateVerdict.Calendar;

        /// <summary>
        /// True when only the achievement keeps the asset from being offered
        /// today: pickers show it greyed with what unlocks it. An asset its
        /// dates or another rule withhold anyway is left out as before.
        /// </summary>
        public static bool HidesOnly(CatalogAsset asset, CalendarDate today) =>
            asset != null && AchievementContent.Current.IsAssetLocked(asset.FullId) &&
            !AssetAvailability.IsAvailable(asset, today) && AssetAvailability.IsAvailableWithout(asset, today, Instance);
    }

    /// <summary>
    /// What a locked thing says unlocks it ("at 2,000 residents",
    /// "achievement: Tram network (Run three tram lines)"), translated, for
    /// the greyed buttons of the HUD (docs/ACHIEVEMENTS.md "What a locked thing says").
    /// </summary>
    public static class UnlockHints
    {
        /// <summary>The achievements that unlock something, any one of them being enough; null when none is given.</summary>
        public static string Achievements(IReadOnlyList<Achievement> by)
        {
            if (by == null || by.Count == 0)
            {
                return null;
            }

            return Alternatives(by.Select(a => string.IsNullOrEmpty(a.Description)
                ? Translations.T("achievement: {0}", Translations.T(a.Name))
                : Translations.T("achievement: {0} ({1})", Translations.T(a.Name), Translations.T(a.Description).TrimEnd('.'))));
        }

        /// <summary>
        /// The achievements of the current content that unlock an asset
        /// ("achievement: Tram network (Run three tram lines)"), for an
        /// editor's refusal; null when none does (#828).
        /// </summary>
        public static string ForAsset(string assetFullId) =>
            string.IsNullOrEmpty(assetFullId) ? null : Achievements(AchievementContent.Current.UnlockedBy(ContentUnlock.Asset(assetFullId)));

        /// <summary>A condition of statistics: its alternatives, each a list of comparisons.</summary>
        public static string Conditions(IReadOnlyList<IReadOnlyList<Comparison>> anyOf) =>
            anyOf == null ? null : Alternatives(anyOf.Select(g => All(g.Select(One))));

        /// <summary>Parts that must all hold, joined; null when there are none.</summary>
        public static string All(IEnumerable<string> parts)
        {
            string joined = string.Join(", ", parts.Where(p => !string.IsNullOrEmpty(p)));
            return joined.Length == 0 ? null : joined;
        }

        static string Alternatives(IEnumerable<string> parts)
        {
            string result = null;
            foreach (string part in parts.Where(p => !string.IsNullOrEmpty(p)))
            {
                result = result == null ? part : Translations.T("{0} or {1}", result, part);
            }

            return result;
        }

        /// <summary>One comparison, in the units scripts see (euros, fractions).</summary>
        public static string One(Comparison c)
        {
            string number = DisplayUnits.Number(c.Value, "#,0.##");
            if (c.Op == ComparisonOp.AtLeast || c.Op == ComparisonOp.Above)
            {
                long whole = (long)c.Value;
                switch (c.Stat)
                {
                    case "population": return Translations.T("at {0} residents", number);
                    case "buildings": return Translations.T("at {0} buildings", number);
                    case "money": return Translations.T("with {0} in the bank", number);
                    case "monthly_income": return Translations.T("at {0} of income in a month", number);
                    case "road_length_m": return Translations.T("with {0} of road", DisplayUnits.Length(c.Value));
                    case "districts": return Translations.N(whole, "with {0} district", "with {0} districts");
                    case "transit_lines": return Translations.N(whole, "with {0} transit line", "with {0} transit lines");
                    case "bus_lines": return Translations.N(whole, "with {0} bus line", "with {0} bus lines");
                    case "tram_lines": return Translations.N(whole, "with {0} tram line", "with {0} tram lines");
                    case "metro_lines": return Translations.N(whole, "with {0} metro line", "with {0} metro lines");
                    case "rail_lines": return Translations.N(whole, "with {0} train line", "with {0} train lines");
                    case "ferry_lines": return Translations.N(whole, "with {0} ferry line", "with {0} ferry lines");
                    case "mayor_terms": return Translations.N(whole, "after {0} term as mayor", "after {0} terms as mayor");
                    case AchievementStats.YearsPlayed: return Translations.N(whole, "after {0} year", "after {0} years");
                    case "approval": return Translations.T("at {0}% approval", DisplayUnits.Number(c.Value * 100.0, "0.#"));
                }
            }

            // Any other statistic by its name, as rulesets and packages write it.
            switch (c.Op)
            {
                case ComparisonOp.AtLeast: return Translations.T("when {0} is at least {1}", c.Stat, number);
                case ComparisonOp.AtMost: return Translations.T("when {0} is at most {1}", c.Stat, number);
                case ComparisonOp.Above: return Translations.T("when {0} is above {1}", c.Stat, number);
                case ComparisonOp.Below: return Translations.T("when {0} is below {1}", c.Stat, number);
                default: return c.ToString();
            }
        }
    }
}
