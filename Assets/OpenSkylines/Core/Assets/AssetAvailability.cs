using System;
using System.Collections.Generic;
using OpenSkylines.Core.Calendar;

namespace OpenSkylines.Core.Assets
{
    /// <summary>What a date rule (<see cref="IAssetDateRule"/>) says about an asset.</summary>
    public enum AssetDateVerdict : byte
    {
        /// <summary>No say: the asset's own dates decide.</summary>
        Calendar,

        /// <summary>Offered whatever its dates say (a scenario's prototype, a cheat).</summary>
        Allow,

        /// <summary>Not offered whatever its dates say (a policy banning diesel buses).</summary>
        Deny,
    }

    /// <summary>
    /// A rule that overrides the calendar for some assets. The game's own is
    /// <see cref="AssetDateOverrides"/> (a policy, the cheat, the scenario, a
    /// mod, an achievement; docs/ASSETS.md "Overriding dates"). Rules must
    /// judge from the asset, the date and saved game state alone, so every
    /// machine decides alike.
    /// </summary>
    public interface IAssetDateRule
    {
        AssetDateVerdict Judge(CatalogAsset asset, CalendarDate today);
    }

    /// <summary>
    /// The calendar gates what can be built and ordered: on a game date only
    /// assets already <c>available</c> and not yet <c>discontinued</c> grow on
    /// zoned land, appear in the pickers or can be bought for a line. What
    /// already stands or runs stays until it is replaced. Dates compare at the
    /// precision both share: an asset available in "1966" is offered from
    /// 1 January 1966, one available in "1966-08" from 1 August 1966; one
    /// discontinued in "1990" is no longer offered from 1 January 1990. An
    /// asset without dates is always offered. Rules added with
    /// <see cref="AddRule"/> come first, in the order added; the first that
    /// has a say decides.
    /// </summary>
    public static class AssetAvailability
    {
        static readonly List<IAssetDateRule> s_Rules = new List<IAssetDateRule>();

        // The last filtered growables, so zoned growth filters once a day, not once a plot.
        static IReadOnlyList<CatalogAsset> s_CachedFrom;
        static long s_CachedDay = long.MinValue;
        static int s_CachedVersion = -1;
        static IReadOnlyList<CatalogAsset> s_Cached;

        /// <summary>Changes whenever the rules change, so cached lists know to refilter.</summary>
        public static int Version { get; private set; }

        public static IReadOnlyList<IAssetDateRule> Rules => s_Rules;

        public static void AddRule(IAssetDateRule rule)
        {
            if (rule == null || s_Rules.Contains(rule)) return;
            s_Rules.Add(rule);
            Version++;
        }

        public static void RemoveRule(IAssetDateRule rule)
        {
            if (s_Rules.Remove(rule)) Version++;
        }

        /// <summary>
        /// Says that a rule now judges differently (an achievement unlocked
        /// what it gated), so cached lists refilter.
        /// </summary>
        public static void RulesChanged() => Version++;

        /// <summary>Drops every rule (a game ends, a test starts).</summary>
        public static void ClearRules()
        {
            if (s_Rules.Count == 0) return;
            s_Rules.Clear();
            Version++;
        }

        /// <summary>A calendar date as a full-precision asset date (only the day counts).</summary>
        public static AssetDate DayOf(CalendarDate today) => new AssetDate(today.Year, today.Month, today.Day);

        /// <summary>Whether the asset's own dates offer it on <paramref name="today"/>, rules aside.</summary>
        public static bool ByDates(AssetDefinition definition, CalendarDate today)
        {
            if (definition == null) return true;
            AssetDate day = DayOf(today);
            if (definition.Available.HasValue && AssetDate.CompareShared(day, definition.Available.Value) < 0) return false;
            if (definition.Discontinued.HasValue && AssetDate.CompareShared(day, definition.Discontinued.Value) >= 0) return false;
            return true;
        }

        /// <summary>Whether the asset is offered on <paramref name="today"/>: the rules first, then its dates.</summary>
        public static bool IsAvailable(CatalogAsset asset, CalendarDate today)
        {
            if (asset == null) return true;
            foreach (IAssetDateRule rule in s_Rules)
            {
                AssetDateVerdict verdict = rule.Judge(asset, today);
                if (verdict != AssetDateVerdict.Calendar) return verdict == AssetDateVerdict.Allow;
            }

            return ByDates(asset.Definition, today);
        }

        /// <summary>Whether the asset would be offered on <paramref name="today"/> without the rule <paramref name="except"/>.</summary>
        public static bool IsAvailableWithout(CatalogAsset asset, CalendarDate today, IAssetDateRule except)
        {
            if (asset == null) return true;
            foreach (IAssetDateRule rule in s_Rules)
            {
                if (ReferenceEquals(rule, except)) continue;
                AssetDateVerdict verdict = rule.Judge(asset, today);
                if (verdict != AssetDateVerdict.Calendar) return verdict == AssetDateVerdict.Allow;
            }

            return ByDates(asset.Definition, today);
        }

        /// <summary>Whether the asset is offered at a calendar millisecond (<c>SimClock.CalendarMs</c>).</summary>
        public static bool IsAvailable(CatalogAsset asset, long calendarMs) => IsAvailable(asset, GameCalendar.ToDate(calendarMs));

        /// <summary>The assets of <paramref name="assets"/> offered on that date, in their order.</summary>
        public static List<CatalogAsset> Filter(IEnumerable<CatalogAsset> assets, long calendarMs)
        {
            var result = new List<CatalogAsset>();
            if (assets == null) return result;
            CalendarDate today = GameCalendar.ToDate(calendarMs);
            foreach (CatalogAsset a in assets)
            {
                if (IsAvailable(a, today)) result.Add(a);
            }

            return result;
        }

        /// <summary>
        /// <see cref="Filter"/> for a list kept between calls (a catalog's
        /// growables): filtered again only when the list, the day or the rules
        /// change. The result must not be changed.
        /// </summary>
        public static IReadOnlyList<CatalogAsset> FilterCached(IReadOnlyList<CatalogAsset> assets, long calendarMs)
        {
            long day = GameCalendar.DayNumber(calendarMs);
            if (!ReferenceEquals(assets, s_CachedFrom) || day != s_CachedDay || Version != s_CachedVersion)
            {
                s_Cached = Filter(assets, calendarMs);
                s_CachedFrom = assets;
                s_CachedDay = day;
                s_CachedVersion = Version;
            }

            return s_Cached;
        }

        /// <summary>
        /// Why the asset is not offered on that date: <c>NotYet</c> (with the
        /// date it comes), <c>Discontinued</c> (with the date it went), a rule
        /// denied it (no date), or null when it is offered.
        /// </summary>
        public static AssetDateBlock? WhyNot(CatalogAsset asset, long calendarMs)
        {
            CalendarDate today = GameCalendar.ToDate(calendarMs);
            if (IsAvailable(asset, today)) return null;
            AssetDefinition d = asset.Definition;
            AssetDate? available = d.Available, discontinued = d.Discontinued;
            foreach (IAssetDateRule rule in s_Rules)
            {
                if (rule.Judge(asset, today) == AssetDateVerdict.Calendar) continue;
                // An override that moved the dates (#83) explains with its dates.
                if (rule is AssetDateOverrides o && o.Decide(asset, today, out AssetDateOverride by) == AssetDateVerdict.Deny && by.Kind == AssetDateOverrideKind.Dates)
                {
                    by.EffectiveDates(d, out available, out discontinued);
                }

                break;
            }

            AssetDate day = DayOf(today);
            if (available.HasValue && AssetDate.CompareShared(day, available.Value) < 0) return new AssetDateBlock(AssetDateBlockKind.NotYet, available.Value);
            if (discontinued.HasValue && AssetDate.CompareShared(day, discontinued.Value) >= 0) return new AssetDateBlock(AssetDateBlockKind.Discontinued, discontinued.Value);
            return new AssetDateBlock(AssetDateBlockKind.Rule, default);
        }
    }

    public enum AssetDateBlockKind : byte
    {
        NotYet,
        Discontinued,
        Rule,
    }

    /// <summary>Why the calendar does not offer an asset (<see cref="AssetAvailability.WhyNot"/>).</summary>
    public readonly struct AssetDateBlock : IEquatable<AssetDateBlock>
    {
        public readonly AssetDateBlockKind Kind;

        /// <summary>The asset's available or discontinued date; default for <see cref="AssetDateBlockKind.Rule"/>.</summary>
        public readonly AssetDate Date;

        public AssetDateBlock(AssetDateBlockKind kind, AssetDate date)
        {
            Kind = kind;
            Date = date;
        }

        public bool Equals(AssetDateBlock other) => Kind == other.Kind && Date == other.Date;
        public override bool Equals(object obj) => obj is AssetDateBlock b && Equals(b);
        public override int GetHashCode() => (int)Kind * 397 ^ Date.GetHashCode();
    }
}
