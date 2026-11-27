using System;
using System.Collections.Generic;
using System.IO;
using OpenSkylines.Core.Achievements;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Setup;

namespace OpenSkylines.Core.Assets
{
    /// <summary>
    /// Who overrides an asset's dates. The order is the precedence: when two
    /// sources speak about the same asset, the earlier one decides
    /// (docs/ASSETS.md "Overriding dates").
    /// </summary>
    public enum AssetDateSource : byte
    {
        /// <summary>A policy the city enacted during play: a ban, or keeping a model in production. Saved.</summary>
        Policy = 0,

        /// <summary>The "every asset at any date" cheat, chosen when the game starts. Derived from the setup.</summary>
        Cheat = 1,

        /// <summary>The scenario's <c>asset_dates</c>, set when it starts. Saved.</summary>
        Scenario = 2,

        /// <summary>A package's <c>[asset_dates]</c> in its mod.toml. Derived from the loaded packages.</summary>
        Mod = 3,

        /// <summary>
        /// An achievement's grant (its <c>asset_dates</c> list): only ever
        /// offers more, never less. Derived from the achievements the game
        /// has (<see cref="GameSetup.Achievements"/>, saved with the setup).
        /// </summary>
        Achievement = 4,
    }

    public enum AssetDateOverrideKind : byte
    {
        /// <summary>Offered whatever its dates say.</summary>
        Always,

        /// <summary>Never offered.</summary>
        Never,

        /// <summary>Offered between other dates; a side left out keeps the asset's own date.</summary>
        Dates,
    }

    /// <summary>
    /// One override: which source says it, which assets it covers
    /// (<c>package/asset</c>, <c>package/*</c> or <c>*</c>) and what it says
    /// (<c>always</c>, <c>never</c>, or dates written <c>1950..1990</c>,
    /// <c>1950..</c> or <c>..1990</c>, each side a year, year-month or full
    /// date as in asset.toml).
    /// </summary>
    public sealed class AssetDateOverride : IEquatable<AssetDateOverride>
    {
        public const string Everything = "*";
        public const string AlwaysWord = "always";
        public const string NeverWord = "never";
        public const string RangeMark = "..";

        public AssetDateSource Source { get; }
        public string SourceId { get; }
        public string Pattern { get; }
        public AssetDateOverrideKind Kind { get; }
        public AssetDate? Available { get; }
        public AssetDate? Discontinued { get; }

        AssetDateOverride(AssetDateSource source, string sourceId, string pattern, AssetDateOverrideKind kind, AssetDate? available, AssetDate? discontinued)
        {
            Source = source;
            SourceId = sourceId;
            Pattern = pattern;
            Kind = kind;
            Available = available;
            Discontinued = discontinued;
        }

        /// <summary>0 for one asset, 1 for a whole package, 2 for everything: the more specific decides first.</summary>
        public int Specificity => Pattern == Everything ? 2 : Pattern.EndsWith("/*", StringComparison.Ordinal) ? 1 : 0;

        /// <summary>What it says, as written: "always", "never", "1950..1990".</summary>
        public string Value => Kind switch
        {
            AssetDateOverrideKind.Always => AlwaysWord,
            AssetDateOverrideKind.Never => NeverWord,
            _ => (Available?.ToString() ?? string.Empty) + RangeMark + (Discontinued?.ToString() ?? string.Empty),
        };

        public override string ToString() => $"{Source} {SourceId}: {Pattern} = {Value}";

        /// <summary>
        /// Reads one override. False with a reason when the pattern or value
        /// is malformed, or the source may not say this (<see cref="WhyNotAllowed"/>).
        /// </summary>
        public static bool TryParse(AssetDateSource source, string sourceId, string pattern, string value, out AssetDateOverride result, out string error)
        {
            result = null;
            if (string.IsNullOrEmpty(sourceId))
            {
                error = "an override needs a source id";
                return false;
            }

            pattern = pattern?.Trim() ?? string.Empty;
            if (!IsPattern(pattern))
            {
                error = $"'{pattern}' is not an asset: write \"package/asset\", \"package/*\" or \"*\"";
                return false;
            }

            value = value?.Trim() ?? string.Empty;
            AssetDateOverrideKind kind;
            AssetDate? available = null, discontinued = null;
            if (value == AlwaysWord) kind = AssetDateOverrideKind.Always;
            else if (value == NeverWord) kind = AssetDateOverrideKind.Never;
            else
            {
                int mark = value.IndexOf(RangeMark, StringComparison.Ordinal);
                if (mark < 0 || value.IndexOf(RangeMark, mark + RangeMark.Length, StringComparison.Ordinal) >= 0)
                {
                    error = $"'{value}' for {pattern} must be \"always\", \"never\" or dates such as \"1950..1990\", \"1950..\" or \"..1990\"";
                    return false;
                }

                string from = value.Substring(0, mark).Trim(), until = value.Substring(mark + RangeMark.Length).Trim();
                if (from.Length == 0 && until.Length == 0)
                {
                    error = $"'{value}' for {pattern} gives no date";
                    return false;
                }

                if (from.Length > 0)
                {
                    if (!AssetDate.TryParse(from, out AssetDate a))
                    {
                        error = $"'{from}' for {pattern} is not a date (\"1966\", \"1966-08\" or \"1966-08-06\")";
                        return false;
                    }

                    available = a;
                }

                if (until.Length > 0)
                {
                    if (!AssetDate.TryParse(until, out AssetDate d))
                    {
                        error = $"'{until}' for {pattern} is not a date (\"1966\", \"1966-08\" or \"1966-08-06\")";
                        return false;
                    }

                    discontinued = d;
                }

                if (available.HasValue && discontinued.HasValue && AssetDate.CompareShared(available.Value, discontinued.Value) >= 0)
                {
                    error = $"'{value}' for {pattern} ends before it starts";
                    return false;
                }

                kind = AssetDateOverrideKind.Dates;
            }

            error = WhyNotAllowed(source, pattern, kind);
            if (error != null)
            {
                return false;
            }

            result = new AssetDateOverride(source, sourceId, pattern, kind, available, discontinued);
            return true;
        }

        /// <summary>Reads one override, throwing <see cref="ArgumentException"/> when it is malformed or not allowed.</summary>
        public static AssetDateOverride Parse(AssetDateSource source, string sourceId, string pattern, string value) =>
            TryParse(source, sourceId, pattern, value, out AssetDateOverride o, out string error) ? o : throw new ArgumentException(error);

        static bool IsPattern(string p)
        {
            if (p == Everything) return true;
            int slash = p.IndexOf('/');
            if (slash <= 0 || slash == p.Length - 1 || p.IndexOf('/', slash + 1) >= 0) return false;
            string asset = p.Substring(slash + 1);
            if (asset != "*" && asset.IndexOf('*') >= 0) return false;
            foreach (char c in p)
            {
                if (char.IsWhiteSpace(c)) return false;
            }

            return p.Substring(0, slash).IndexOf('*') < 0;
        }

        /// <summary>
        /// Who may say what (docs/ASSETS.md "Overriding dates"), or null when
        /// allowed. Only the cheat covers every asset, and it only says
        /// <c>always</c>; a policy says <c>always</c> or <c>never</c>; an
        /// achievement never says <c>never</c> (it grants, it does not take
        /// away); a scenario and a mod say anything about an asset or a package.
        /// </summary>
        public static string WhyNotAllowed(AssetDateSource source, string pattern, AssetDateOverrideKind kind)
        {
            bool all = pattern == Everything;
            switch (source)
            {
                case AssetDateSource.Cheat:
                    return all && kind == AssetDateOverrideKind.Always ? null : "the cheat only offers every asset (\"*\" = \"always\")";
                case AssetDateSource.Policy:
                    if (all) return "a policy names assets or packages, not \"*\"";
                    return kind == AssetDateOverrideKind.Dates ? "a policy says \"always\" or \"never\", not dates" : null;
                case AssetDateSource.Achievement:
                    if (all) return "an achievement names assets or packages, not \"*\"";
                    return kind == AssetDateOverrideKind.Never ? "an achievement offers assets, it cannot withdraw them" : null;
                case AssetDateSource.Scenario:
                case AssetDateSource.Mod:
                    return all ? "only the cheat covers every asset (\"*\")" : null;
                default:
                    return $"unknown source {source}";
            }
        }

        /// <summary>Whether it covers the asset (by its <c>package/asset</c> full id).</summary>
        public bool Matches(CatalogAsset asset)
        {
            if (asset == null) return false;
            if (Pattern == Everything) return true;
            string full = asset.FullId ?? string.Empty;
            return Specificity == 1
                ? full.Length > Pattern.Length - 1 && string.CompareOrdinal(full, 0, Pattern, 0, Pattern.Length - 1) == 0
                : string.Equals(full, Pattern, StringComparison.Ordinal);
        }

        /// <summary>The dates it gives the asset: its own, with the sides this override sets replaced.</summary>
        public void EffectiveDates(AssetDefinition definition, out AssetDate? available, out AssetDate? discontinued)
        {
            available = Available ?? definition?.Available;
            discontinued = Discontinued ?? definition?.Discontinued;
        }

        /// <summary>What it says about a covered asset on <paramref name="today"/> (Calendar when it does not cover it).</summary>
        public AssetDateVerdict Judge(CatalogAsset asset, CalendarDate today)
        {
            if (!Matches(asset)) return AssetDateVerdict.Calendar;
            AssetDateVerdict verdict;
            switch (Kind)
            {
                case AssetDateOverrideKind.Always: verdict = AssetDateVerdict.Allow; break;
                case AssetDateOverrideKind.Never: verdict = AssetDateVerdict.Deny; break;
                default:
                    EffectiveDates(asset.Definition, out AssetDate? a, out AssetDate? d);
                    AssetDate day = AssetAvailability.DayOf(today);
                    bool offered = (!a.HasValue || AssetDate.CompareShared(day, a.Value) >= 0) && (!d.HasValue || AssetDate.CompareShared(day, d.Value) < 0);
                    verdict = offered ? AssetDateVerdict.Allow : AssetDateVerdict.Deny;
                    break;
            }

            // An achievement grants: where it would withdraw, the others (and the calendar) decide.
            return Source == AssetDateSource.Achievement && verdict == AssetDateVerdict.Deny ? AssetDateVerdict.Calendar : verdict;
        }

        public bool Equals(AssetDateOverride o) => o != null && Source == o.Source && SourceId == o.SourceId && Pattern == o.Pattern && Kind == o.Kind &&
            Nullable.Equals(Available, o.Available) && Nullable.Equals(Discontinued, o.Discontinued);

        public override bool Equals(object obj) => Equals(obj as AssetDateOverride);
        public override int GetHashCode() => ((int)Source * 397) ^ (SourceId?.GetHashCode() ?? 0) ^ (Pattern?.GetHashCode() ?? 0) * 31 ^ (int)Kind;

        /// <summary>Deciding order: source, then the most specific pattern, then source id and pattern (ordinal).</summary>
        internal static int Compare(AssetDateOverride x, AssetDateOverride y)
        {
            int c = x.Source.CompareTo(y.Source);
            if (c != 0) return c;
            c = x.Specificity.CompareTo(y.Specificity);
            if (c != 0) return c;
            c = string.CompareOrdinal(x.SourceId, y.SourceId);
            return c != 0 ? c : string.CompareOrdinal(x.Pattern, y.Pattern);
        }
    }

    /// <summary>
    /// The date overrides of the running game (<see cref="Game"/>), one
    /// <see cref="IAssetDateRule"/> holding every source's overrides in deciding
    /// order: the first that covers an asset and has a say decides. Rebuilt
    /// for every game: <see cref="BeginGame"/> clears every rule and the old
    /// game's overrides and reads the packages' <c>[asset_dates]</c>; the
    /// cheat's and the achievements' follow the game's setup, itself saved
    /// (<see cref="SyncDerived"/>); the scenario's (set when it starts) and
    /// policies' (changed by commands during play) are game state, saved in
    /// section <c>assets.dates</c>;
    /// <see cref="EndGame"/> clears everything when the game is left.
    /// Main thread.
    /// </summary>
    public sealed class AssetDateOverrides : IAssetDateRule
    {
        /// <summary>Source id of the "every asset at any date" cheat's one override.</summary>
        public const string CheatSourceId = "any_era_assets";

        /// <summary>Layout of <see cref="WriteSaved"/>.</summary>
        public const int SaveVersion = 1;

        /// <summary>The mod.toml table a package lists its overrides in.</summary>
        public const string ManifestTable = "asset_dates";

        readonly List<AssetDateOverride> m_Entries = new List<AssetDateOverride>();

        /// <summary>The running game's overrides.</summary>
        public static AssetDateOverrides Game { get; } = new AssetDateOverrides(true);

        /// <summary>Every override, in deciding order.</summary>
        public IReadOnlyList<AssetDateOverride> Entries => m_Entries;

        /// <summary>Whether a source's overrides are game state written to the save (the others are derived again on loading).</summary>
        public static bool IsSaved(AssetDateSource source) => source == AssetDateSource.Policy || source == AssetDateSource.Scenario;

        // Game only: the derived sources follow the running game's setup and achievement catalog.
        readonly bool m_FollowsGame;
        GameSetup m_SyncedSetup;
        Cheats m_SyncedCheats;
        string[] m_SyncedAchievements;
        AchievementCatalog m_SyncedCatalog;

        public AssetDateOverrides()
        {
        }

        AssetDateOverrides(bool followsGame)
        {
            m_FollowsGame = followsGame;
        }

        public AssetDateVerdict Judge(CatalogAsset asset, CalendarDate today) => Decide(asset, today, out _);

        /// <summary>The verdict and the override that gave it (null for Calendar).</summary>
        public AssetDateVerdict Decide(CatalogAsset asset, CalendarDate today, out AssetDateOverride decidedBy)
        {
            if (m_FollowsGame) SyncDerived();
            foreach (AssetDateOverride o in m_Entries)
            {
                AssetDateVerdict v = o.Judge(asset, today);
                if (v != AssetDateVerdict.Calendar)
                {
                    decidedBy = o;
                    return v;
                }
            }

            decidedBy = null;
            return AssetDateVerdict.Calendar;
        }

        /// <summary>
        /// Replaces everything <paramref name="sourceId"/> of <paramref name="source"/>
        /// says by <paramref name="overrides"/> (none removes it). Throws
        /// <see cref="ArgumentException"/>, changing nothing, when one belongs
        /// to another source or covers the same assets twice.
        /// </summary>
        public void Set(AssetDateSource source, string sourceId, IEnumerable<AssetDateOverride> overrides)
        {
            var add = new List<AssetDateOverride>();
            var patterns = new HashSet<string>(StringComparer.Ordinal);
            foreach (AssetDateOverride o in overrides ?? Array.Empty<AssetDateOverride>())
            {
                if (o == null) continue;
                if (o.Source != source || o.SourceId != sourceId) throw new ArgumentException($"{o} is not {source} {sourceId}'s");
                if (!patterns.Add(o.Pattern)) throw new ArgumentException($"{source} {sourceId} names {o.Pattern} twice");
                add.Add(o);
            }

            m_Entries.RemoveAll(o => o.Source == source && o.SourceId == sourceId);
            m_Entries.AddRange(add);
            Changed();
        }

        /// <summary>Drops what <paramref name="sourceId"/> of <paramref name="source"/> says. False when it said nothing.</summary>
        public bool Remove(AssetDateSource source, string sourceId)
        {
            if (m_Entries.RemoveAll(o => o.Source == source && o.SourceId == sourceId) == 0) return false;
            Changed();
            return true;
        }

        /// <summary>The ids of a source that say something, in order.</summary>
        public List<string> SourceIds(AssetDateSource source)
        {
            var ids = new List<string>();
            foreach (AssetDateOverride o in m_Entries)
            {
                if (o.Source == source && !ids.Contains(o.SourceId)) ids.Add(o.SourceId);
            }

            return ids;
        }

        /// <summary>Drops every override.</summary>
        public void Clear()
        {
            if (m_Entries.Count == 0) return;
            m_Entries.Clear();
            Changed();
        }

        /// <summary>Turns the cheat's override on or off from the game's cheats.</summary>
        public void SetCheats(Cheats cheats)
        {
            bool on = (cheats & Cheats.AnyEraAssets) == Cheats.AnyEraAssets;
            Set(AssetDateSource.Cheat, CheatSourceId, on
                ? new[] { AssetDateOverride.Parse(AssetDateSource.Cheat, CheatSourceId, AssetDateOverride.Everything, AssetDateOverride.AlwaysWord) }
                : null);
        }

        /// <summary>
        /// Sets the achievement grants from the achievements a game has: each
        /// one's <c>asset_dates</c> list (strings <c>"package/asset = 1950.."</c>;
        /// docs/ASSETS.md "Overriding dates"). Unknown ids, and achievements
        /// without the key, give nothing. Broken entries are left out and
        /// reported in <paramref name="errors"/>.
        /// </summary>
        public void SetAchievements(AchievementCatalog catalog, IEnumerable<string> have, List<string> errors = null)
        {
            m_Entries.RemoveAll(o => o.Source == AssetDateSource.Achievement);
            var ids = new SortedSet<string>(have ?? Array.Empty<string>(), StringComparer.Ordinal);
            foreach (string id in ids)
            {
                Achievement a = catalog?.Find(id);
                if (a?.Raw == null || !a.Raw.TryGetValue(ManifestTable, out object raw)) continue;
                var lines = new List<string>();
                if (raw is string one) lines.Add(one);
                else if (raw is IEnumerable<object> list)
                {
                    foreach (object item in list)
                    {
                        if (item is string line) lines.Add(line);
                        else errors?.Add($"{id}: {ManifestTable}: each entry is a string such as \"package/asset = 1950..\"");
                    }
                }
                else
                {
                    errors?.Add($"{id}: {ManifestTable} must be a list of strings such as \"package/asset = 1950..\"");
                    continue;
                }

                m_Entries.AddRange(ReadLines(AssetDateSource.Achievement, id, lines, errors));
            }

            Changed();
        }

        /// <summary>
        /// For <see cref="Game"/>: brings the derived sources up to date with
        /// <see cref="GameSetup.Current"/> (the cheat, the achievements the
        /// game has) and <see cref="AchievementCatalog.Current"/>. Cheap when
        /// nothing changed; called before every judgement.
        /// </summary>
        public void SyncDerived()
        {
            GameSetup setup = GameSetup.Current;
            Cheats cheats = setup?.Cheats ?? Cheats.None;
            if (!ReferenceEquals(setup, m_SyncedSetup) || cheats != m_SyncedCheats)
            {
                m_SyncedSetup = setup;
                m_SyncedCheats = cheats;
                SetCheats(cheats);
            }

            string[] have = setup?.Achievements;
            AchievementCatalog catalog = AchievementCatalog.Current;
            if (!ReferenceEquals(have, m_SyncedAchievements) || !ReferenceEquals(catalog, m_SyncedCatalog))
            {
                m_SyncedAchievements = have;
                m_SyncedCatalog = catalog;
                SetAchievements(catalog, have);
            }
        }

        void ForgetSynced()
        {
            m_SyncedSetup = null;
            m_SyncedCheats = Cheats.None;
            m_SyncedAchievements = null;
            m_SyncedCatalog = null;
        }

        void Changed()
        {
            m_Entries.Sort(AssetDateOverride.Compare);
            AssetAvailability.RulesChanged();
        }

        // ---------- Lifecycle ----------

        /// <summary>
        /// A game starts (new or loaded): drops every date rule and the last
        /// game's overrides, puts <see cref="Game"/> in force and reads the
        /// <c>[asset_dates]</c> of <paramref name="loadOrder"/>'s packages. A
        /// broken entry is left out and reported in <paramref name="errors"/>.
        /// The scenario's and policies' are set afterwards (or read from the
        /// save); the cheat's and achievements' follow the game's setup.
        /// </summary>
        public static void BeginGame(IEnumerable<ModPackage> loadOrder, List<string> errors = null)
        {
            AssetAvailability.ClearRules();
            Game.Clear();
            Game.ForgetSynced();
            AssetAvailability.AddRule(Game);
            if (loadOrder == null) return;
            foreach (ModPackage package in loadOrder)
            {
                List<AssetDateOverride> mine = FromManifest(package, errors);
                if (mine.Count > 0) Game.Set(AssetDateSource.Mod, package.Id, mine);
            }
        }

        /// <summary>The game is left: no rule and no override stays behind for the next.</summary>
        public static void EndGame()
        {
            Game.Clear();
            Game.ForgetSynced();
            AssetAvailability.ClearRules();
        }

        // ---------- Reading ----------

        /// <summary>
        /// Reads <c>pattern = value</c> pairs (a mod.toml table, a scenario's
        /// Lua table, an achievement's grant) as one source's overrides, in
        /// pattern order. Malformed or not allowed pairs are left out and
        /// reported in <paramref name="errors"/> (prefixed with the source).
        /// </summary>
        public static List<AssetDateOverride> Read(AssetDateSource source, string sourceId, IEnumerable<KeyValuePair<string, string>> pairs, List<string> errors = null)
        {
            var result = new List<AssetDateOverride>();
            if (pairs == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var sorted = new List<KeyValuePair<string, string>>(pairs);
            sorted.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.Key, b.Key);
                return c != 0 ? c : string.CompareOrdinal(a.Value, b.Value);
            });
            foreach (KeyValuePair<string, string> pair in sorted)
            {
                if (!AssetDateOverride.TryParse(source, sourceId, pair.Key, pair.Value, out AssetDateOverride o, out string error))
                {
                    errors?.Add($"{sourceId}: {ManifestTable}: {error}");
                }
                else if (!seen.Add(o.Pattern))
                {
                    errors?.Add($"{sourceId}: {ManifestTable}: {o.Pattern} is listed twice");
                }
                else
                {
                    result.Add(o);
                }
            }

            return result;
        }

        /// <summary>
        /// Reads <c>"pattern = value"</c> lines (where a nested table cannot
        /// be written, as in an achievement's table) with <see cref="Read"/>.
        /// </summary>
        public static List<AssetDateOverride> ReadLines(AssetDateSource source, string sourceId, IEnumerable<string> lines, List<string> errors = null)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            foreach (string line in lines ?? Array.Empty<string>())
            {
                int eq = line?.IndexOf('=') ?? -1;
                if (eq < 0)
                {
                    errors?.Add($"{sourceId}: {ManifestTable}: '{line}' must read \"package/asset = value\"");
                    continue;
                }

                pairs.Add(new KeyValuePair<string, string>(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim()));
            }

            return Read(source, sourceId, pairs, errors);
        }

        /// <summary>A package's <c>[asset_dates]</c> table: <c>"package/asset" = "never"</c> and so on.</summary>
        public static List<AssetDateOverride> FromManifest(ModPackage package, List<string> errors = null)
        {
            if (package?.Manifest?.Raw == null || !package.Manifest.Raw.TryGetValue(ManifestTable, out object raw)) return new List<AssetDateOverride>();
            if (!(raw is IEnumerable<KeyValuePair<string, object>> table))
            {
                errors?.Add($"{package.Id}: {ManifestTable} must be a table");
                return new List<AssetDateOverride>();
            }

            var pairs = new List<KeyValuePair<string, string>>();
            foreach (KeyValuePair<string, object> e in table)
            {
                if (e.Value is string s) pairs.Add(new KeyValuePair<string, string>(e.Key, s));
                else errors?.Add($"{package.Id}: {ManifestTable}: {e.Key} must be a string (\"always\", \"never\" or \"1950..1990\")");
            }

            return Read(AssetDateSource.Mod, package.Id, pairs, errors);
        }

        // ---------- Saving ----------

        /// <summary>Writes the saved sources' overrides (<see cref="IsSaved"/>), in deciding order.</summary>
        public void WriteSaved(BinaryWriter o)
        {
            int n = 0;
            foreach (AssetDateOverride e in m_Entries) if (IsSaved(e.Source)) n++;
            o.Write(n);
            foreach (AssetDateOverride e in m_Entries)
            {
                if (!IsSaved(e.Source)) continue;
                o.Write((byte)e.Source);
                o.Write(e.SourceId);
                o.Write(e.Pattern);
                o.Write(e.Value);
            }
        }

        /// <summary>
        /// Replaces the saved sources' overrides by those <see cref="WriteSaved"/>
        /// wrote; the packages' and the cheat's stay. An entry this build no
        /// longer accepts is left out and reported in <paramref name="warnings"/>.
        /// </summary>
        public void ReadSaved(BinaryReader i, int version, List<string> warnings = null)
        {
            if (version < 1 || version > SaveVersion) throw new InvalidDataException($"asset date overrides: unknown version {version}");
            m_Entries.RemoveAll(e => IsSaved(e.Source));
            int n = i.ReadInt32();
            var patterns = new HashSet<string>(StringComparer.Ordinal);
            for (int k = 0; k < n; k++)
            {
                var source = (AssetDateSource)i.ReadByte();
                string sourceId = i.ReadString(), pattern = i.ReadString(), value = i.ReadString();
                if (!IsSaved(source) || !AssetDateOverride.TryParse(source, sourceId, pattern, value, out AssetDateOverride o, out string error))
                {
                    warnings?.Add($"asset date override left out: {source} {sourceId}: {pattern} = {value}");
                    continue;
                }

                if (patterns.Add((byte)source + "\n" + sourceId + "\n" + pattern)) m_Entries.Add(o);
            }

            Changed();
        }

        /// <summary>A save from before overrides were saved: none from the scenario, policies or achievements.</summary>
        public void ClearSaved()
        {
            if (m_Entries.RemoveAll(e => IsSaved(e.Source)) > 0) Changed();
        }
    }
}
