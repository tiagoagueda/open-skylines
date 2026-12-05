using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OpenSquare.Core.Assets;
using OpenSquare.Core.Localization;
using OpenSquare.Core.Setup;

namespace OpenSquare.Core.Modding
{
    /// <summary>Where a compatibility badge's claim comes from (#409).</summary>
    public enum ModCompatibilityEvidence
    {
        /// <summary>The manifest says so; nobody checked it on this game version.</summary>
        Declared,
        /// <summary>Checked on this game version (<see cref="ModVerification"/>) and it passed.</summary>
        Verified,
        /// <summary>Checked on this game version and it failed.</summary>
        FailedCheck,
    }

    /// <summary>One verification of one package version, on one game version, with its content hash.</summary>
    public sealed class ModVerificationResult
    {
        public string Id = string.Empty;
        public SemVersion Version;

        /// <summary>The package's content hash (<see cref="ModContentHash"/>) in hex: a result only holds for these files.</summary>
        public string ContentHash = string.Empty;

        /// <summary>The game version it was checked on.</summary>
        public SemVersion Game;

        public bool Passed;

        /// <summary>When it ran, UTC, whole seconds.</summary>
        public DateTime CheckedUtc;

        /// <summary>Why it failed, one line each, in English like the loaders' own errors; empty when it passed.</summary>
        public List<string> Failures = new List<string>();

        /// <summary>What was checked and what was not, one line each.</summary>
        public List<string> Log = new List<string>();

        public ModCompatibilityEvidence Evidence => Passed ? ModCompatibilityEvidence.Verified : ModCompatibilityEvidence.FailedCheck;

        public override string ToString() => $"{Id} {Version} on {Game}: {(Passed ? "passed" : "failed")} ({Failures.Count} failures)";
    }

    /// <summary>
    /// Verified compatibility (#409): instead of trusting a package's
    /// manifest, checks it against this build. It loads what Core can load
    /// without Unity: the manifest against this game version and plugin
    /// API, the dependencies (when the installed packages are given), every
    /// listed file being there, road presets and every <c>asset.toml</c>
    /// parsing (with its model present), Lua plugins calling only
    /// <c>game.*</c> functions that exist (<see cref="LuaGameFunctions"/>),
    /// and its texts being English with sound language files
    /// (<see cref="PackageTranslations"/>).
    /// What it cannot check yet is logged as not checked: Lua rulesets and
    /// scenarios (they need the Lua runtime; the game registers that check
    /// with <see cref="ExtraChecks"/>), and the references of C# assemblies.
    /// The result is kept per content hash and game version
    /// (<see cref="ModVerificationStore"/>); the badge says Verified,
    /// Declared or Failed check. <c>ossign check</c> runs the same check.
    /// </summary>
    public static class ModVerification
    {
        /// <summary>
        /// Every function of the <c>game</c> table a Lua plugin can call
        /// (Scripting/LuaSandbox.cs). Keep in step with it: a plugin calling
        /// a name not here fails verification. <c>game.api</c> is a table.
        /// </summary>
        public static readonly IReadOnlyList<string> LuaGameFunctions = new[]
        {
            "api", "can", "command", "date", "has_stat", "is_unlocked", "log", "query", "stat", "tick",
        };

        /// <summary>
        /// More checks a part of the game can add (the Lua runtime for
        /// rulesets and scenarios): each returns failure lines for a package
        /// (empty when it passes) and may add log lines. Registered once per name.
        /// </summary>
        /// <param name="installed">Every installed package (to load the package with what it needs), or null.</param>
        public delegate IEnumerable<string> Check(ModPackage package, IReadOnlyCollection<ModPackage> installed, List<string> log);

        /// <summary>The game's types C# assemblies are checked against (<see cref="AssemblyReferences.ReflectionGameTypes"/>: those loaded now).</summary>
        public static AssemblyReferences.IGameTypes GameTypes = new AssemblyReferences.ReflectionGameTypes();

        static readonly List<(string Name, Check Run)> s_Extra = new List<(string, Check)>();

        public static IReadOnlyList<(string Name, Check Run)> ExtraChecks => s_Extra;

        public static void Register(string name, Check check)
        {
            lock (s_Extra)
            {
                if (s_Extra.Any(e => e.Name == name)) return;
                s_Extra.Add((name, check));
            }
        }

        /// <summary>Most failures kept per result (a broken package can have thousands).</summary>
        public const int MaxLines = 200;

        static readonly Regex s_GameCall = new Regex(@"(?<![A-Za-z0-9_.:])game\s*[.:]\s*([A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant);

        /// <param name="installed">Every installed package, to check the dependencies against; null skips that (a CI run on one package).</param>
        /// <param name="nowUtc">When it ran (tests pass a fixed time).</param>
        public static ModVerificationResult Verify(ModPackage package, IReadOnlyCollection<ModPackage> installed = null,
            SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null, DateTime? nowUtc = null)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));
            SemVersion game = gameVersion ?? GameVersion.Current;
            IReadOnlyList<string> apis = supportedApis ?? GameVersion.SupportedApis;
            DateTime now = nowUtc ?? DateTime.UtcNow;
            var r = new ModVerificationResult
            {
                Id = package.Id,
                Version = package.Version,
                Game = game,
                CheckedUtc = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc),
            };
            try
            {
                r.ContentHash = ModSigning.Hex(ModContentHash.Compute(package));
            }
            catch (ModException e)
            {
                r.Failures.Add(e.Message);
            }

            // The manifest against this build, and the dependencies when we know what is installed.
            if (installed != null)
            {
                ModCompatibilityReport declared = ModCompatibility.Check(package, installed, game, apis);
                if (declared.State != ModCompatibilityState.Compatible) r.Failures.AddRange(declared.Reasons);
            }
            else
            {
                ModManifest m = package.Manifest;
                if (!m.Game.Matches(game)) r.Failures.Add($"{package.Id}: made for game versions {m.Game.Text}, not {game}");
                if (m.Api.Length > 0 && !apis.Contains(m.Api)) r.Failures.Add($"{package.Id}: needs plugin API {m.Api}; this game has {string.Join(", ", apis)}");
            }

            r.Log.Add(installed == null
                ? "manifest: game range and plugin API checked; dependencies not checked (no installed packages given)"
                : "manifest: game range, plugin API and dependencies checked");

            // Every listed file is there.
            var missing = new List<string>();
            ModDiagnostics.ListedFiles(package, missing);
            r.Failures.AddRange(missing);

            List<string> files;
            try
            {
                files = package.ListFiles().ToList();
            }
            catch (ModException e)
            {
                r.Failures.Add(e.Message);
                files = new List<string>();
            }

            // Road presets: TOML.
            var broken = new List<string>();
            ModOverlaps.RoadPresetIds(package, broken);
            r.Failures.AddRange(broken);
            if (package.Manifest.Roads.Count > 0) r.Log.Add($"roads: {package.Manifest.Roads.Count} preset files read");

            // Every asset definition parses and has its model.
            int assets = 0;
            foreach (string path in files.Where(IsAssetDefinition))
            {
                assets++;
                string folder = path.Substring(0, path.Length - AssetDefinition.FileName.Length);
                try
                {
                    AssetDefinition a = AssetDefinition.Parse(package.ReadText(path));
                    if (!string.IsNullOrEmpty(a.Model) && !package.Exists(folder + a.Model))
                    {
                        r.Failures.Add($"{package.Id}: {path}: its model {a.Model} is not in the package");
                    }

                    // A name or description with a unit the game cannot read is shown as written (issue #776): a warning, not a failure.
                    foreach (string unit in NameUnits.Unreadable(a.Name).Concat(NameUnits.Unreadable(a.Description)).Distinct())
                    {
                        r.Log.Add($"warning: {package.Id}: {path}: \"{unit}\" in its name or description is a unit the game cannot read; it shows as written in every unit system (lengths in m, km, cm, mm, in, ft, yd and mi are converted)");
                    }
                }
                catch (ModException e)
                {
                    r.Failures.Add($"{package.Id}: {path}: {e.Message}");
                }
            }

            if (assets > 0) r.Log.Add($"assets: {assets} definitions read");

            // Lua plugins call only game functions that exist.
            var known = new HashSet<string>(LuaGameFunctions, StringComparer.Ordinal);
            foreach (string path in package.Manifest.Plugins.Where(p => p.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)))
            {
                if (!SafeExists(package, path)) continue; // reported as a missing listed file
                foreach (string name in GameCalls(package.ReadText(path)).Where(n => !known.Contains(n)).Distinct().OrderBy(n => n, StringComparer.Ordinal))
                {
                    r.Failures.Add($"{package.Id}: {path} calls game.{name}, which this game version does not have");
                }
            }

            if (package.Manifest.Plugins.Count > 0) r.Log.Add($"plugins: {package.Manifest.Plugins.Count} Lua files checked against the game API");
            if (package.Manifest.Rulesets.Count + package.Manifest.Scenarios.Count + package.Manifest.Governance.Count + package.Manifest.Policies.Count > 0
                && !s_Extra.Any())
            {
                r.Log.Add("not checked: rulesets, scenarios, governance and policies are Lua and need the game's Lua runtime");
            }

            // Its texts are English, and its language files are sound (#821). A broken
            // translation entry only warns: the game leaves it out and shows the English.
            PackageTranslationReport languages = PackageTranslations.CheckFiles(package);
            r.Failures.AddRange(languages.Errors);
            r.Log.AddRange(languages.Infos);
            r.Log.AddRange(languages.Warnings.Select(w => "warning: " + w));

            // C# assemblies use only game types and members that exist, read from their metadata (never loaded or run).
            int assemblies = 0;
            foreach (string path in package.Manifest.Assemblies)
            {
                if (!SafeExists(package, path)) continue; // reported as a missing listed file
                try
                {
                    foreach (string missingMember in AssemblyReferences.Missing(package.ReadBytes(path), GameTypes))
                    {
                        r.Failures.Add($"{package.Id}: {path} uses {missingMember}, which this game version does not have");
                    }

                    assemblies++;
                }
                catch (BadImageFormatException e)
                {
                    r.Failures.Add($"{package.Id}: {path} is not a .NET assembly the game can read ({e.Message})");
                }
            }

            if (assemblies > 0) r.Log.Add($"C#: {assemblies} assemblies checked against the game's types and members (assemblies not loaded now are not checked)");

            List<(string Name, Check Run)> extra;
            lock (s_Extra) extra = s_Extra.ToList();
            foreach ((string name, Check run) in extra)
            {
                try
                {
                    r.Failures.AddRange(run(package, installed, r.Log) ?? Enumerable.Empty<string>());
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    r.Failures.Add($"{package.Id}: the {name} check failed: {e.Message}");
                }
            }

            r.Failures = r.Failures.Distinct().Take(MaxLines).ToList();
            r.Log = r.Log.Take(MaxLines).ToList();
            r.Passed = r.Failures.Count == 0;
            return r;
        }

        static bool SafeExists(ModPackage package, string path)
        {
            try
            {
                return package.Exists(path);
            }
            catch (ModException)
            {
                return false;
            }
        }

        /// <summary><c>assets/&lt;id&gt;/asset.toml</c>.</summary>
        static bool IsAssetDefinition(string path)
        {
            string[] parts = path.Split('/');
            return parts.Length == 3 && parts[0] == "assets" && parts[2] == AssetDefinition.FileName;
        }

        /// <summary>
        /// The names a Lua source calls or reads on <c>game</c>
        /// (<c>game.x</c>, <c>game:x</c>), outside comments and strings.
        /// </summary>
        public static List<string> GameCalls(string lua)
        {
            string code = StripCommentsAndStrings(lua ?? string.Empty);
            return s_GameCall.Matches(code).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        }

        /// <summary>Lua source with comments and string literals blanked out (long brackets included), so names inside them do not count.</summary>
        public static string StripCommentsAndStrings(string lua)
        {
            var sb = new StringBuilder(lua.Length);
            int i = 0;
            while (i < lua.Length)
            {
                char c = lua[i];
                if (c == '-' && i + 1 < lua.Length && lua[i + 1] == '-')
                {
                    i += 2;
                    int level = LongBracket(lua, i);
                    if (level >= 0)
                    {
                        i = SkipLong(lua, i, level);
                    }
                    else
                    {
                        while (i < lua.Length && lua[i] != '\n') i++;
                    }

                    sb.Append(' ');
                    continue;
                }

                if (c == '[')
                {
                    int level = LongBracket(lua, i);
                    if (level >= 0)
                    {
                        i = SkipLong(lua, i, level);
                        sb.Append("\"\"");
                        continue;
                    }
                }

                if (c == '"' || c == '\'')
                {
                    i++;
                    while (i < lua.Length && lua[i] != c && lua[i] != '\n')
                    {
                        if (lua[i] == '\\') i++;
                        i++;
                    }

                    i++;
                    sb.Append("\"\"");
                    continue;
                }

                sb.Append(c);
                i++;
            }

            return sb.ToString();
        }

        /// <summary>The level of a long bracket <c>[==[</c> opening at <paramref name="at"/>, or -1.</summary>
        static int LongBracket(string s, int at)
        {
            if (at >= s.Length || s[at] != '[') return -1;
            int j = at + 1;
            while (j < s.Length && s[j] == '=') j++;
            return j < s.Length && s[j] == '[' ? j - at - 1 : -1;
        }

        static int SkipLong(string s, int at, int level)
        {
            string close = "]" + new string('=', level) + "]";
            int end = s.IndexOf(close, at + level + 2, StringComparison.Ordinal);
            return end < 0 ? s.Length : end + close.Length;
        }

        /// <summary>
        /// The badge's evidence for a report: Verified or Failed check when
        /// <paramref name="result"/> is for this package version on this game
        /// version, else Declared.
        /// </summary>
        public static ModCompatibilityEvidence EvidenceFor(ModCompatibilityReport report, ModVerificationResult result, SemVersion? gameVersion = null)
        {
            SemVersion game = gameVersion ?? GameVersion.Current;
            if (report == null || result == null || result.Id != report.Package.Id || result.Version != report.Package.Version || result.Game != game)
            {
                return ModCompatibilityEvidence.Declared;
            }

            return result.Evidence;
        }

        /// <summary>Its English name, for <see cref="Translations.T(string)"/>.</summary>
        public static string EnglishName(ModCompatibilityEvidence evidence)
        {
            switch (evidence)
            {
                case ModCompatibilityEvidence.Verified: return Translations.Mark("Verified");
                case ModCompatibilityEvidence.FailedCheck: return Translations.Mark("Failed check");
                default: return Translations.Mark("Declared");
            }
        }
    }

    /// <summary>
    /// Verification results kept between runs, in <c>verification.toml</c>
    /// in the user content folder: one table per package version, with the
    /// content hash and game version it holds for. A result whose hash or
    /// game version no longer match is ignored (the check runs again).
    /// Hand edits that do not parse are dropped. Thread safe.
    /// </summary>
    public sealed class ModVerificationStore
    {
        public const string FileName = "verification.toml";

        /// <summary>Most results kept; the oldest go first.</summary>
        public const int MaxEntries = 2000;

        readonly object m_Lock = new object();
        readonly Dictionary<string, ModVerificationResult> m_Results = new Dictionary<string, ModVerificationResult>(StringComparer.Ordinal);

        static string Key(string id, SemVersion version) => id + " " + version;

        public int Count
        {
            get
            {
                lock (m_Lock) return m_Results.Count;
            }
        }

        public void Record(ModVerificationResult result)
        {
            lock (m_Lock)
            {
                m_Results[Key(result.Id, result.Version)] = result;
                if (m_Results.Count > MaxEntries)
                {
                    foreach (string old in m_Results.OrderBy(kv => kv.Value.CheckedUtc).Take(m_Results.Count - MaxEntries).Select(kv => kv.Key).ToList())
                    {
                        m_Results.Remove(old);
                    }
                }
            }
        }

        /// <summary>The result for this package version on <paramref name="gameVersion"/>, if its files are still the ones checked; else null.</summary>
        /// <param name="hashOf">The package's content hash in hex (computed only when a result exists).</param>
        public ModVerificationResult Find(ModPackage package, Func<ModPackage, string> hashOf = null, SemVersion? gameVersion = null)
        {
            SemVersion game = gameVersion ?? GameVersion.Current;
            ModVerificationResult r;
            lock (m_Lock)
            {
                if (!m_Results.TryGetValue(Key(package.Id, package.Version), out r)) return null;
            }

            if (r.Game != game) return null;
            string hash;
            try
            {
                hash = hashOf != null ? hashOf(package) : ModSigning.Hex(ModContentHash.Compute(package));
            }
            catch (Exception e) when (e is ModException || e is IOException || e is UnauthorizedAccessException)
            {
                return null;
            }

            return string.Equals(hash, r.ContentHash, StringComparison.OrdinalIgnoreCase) ? r : null;
        }

        public string ToToml()
        {
            var w = new TomlWriter();
            w.Comment("Package checks against game versions (Content page, \"Check\"). Written by the game.");
            lock (m_Lock)
            {
                foreach (ModVerificationResult r in m_Results.Values.OrderBy(v => v.Id, StringComparer.Ordinal).ThenBy(v => v.Version))
                {
                    w.Table(Key(r.Id, r.Version));
                    w.Set("hash", r.ContentHash ?? string.Empty);
                    w.Set("game", r.Game.ToString());
                    w.Set("passed", r.Passed);
                    w.Set("checked", r.CheckedUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    w.Set("failures", r.Failures.Select(OneLine));
                    w.Set("log", r.Log.Select(OneLine));
                }
            }

            return w.ToString();
        }

        static string OneLine(string s) => (s ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ');

        public static ModVerificationStore Parse(string toml, List<string> errors = null)
        {
            var store = new ModVerificationStore();
            Dictionary<string, object> root;
            try
            {
                root = TomlLite.Parse(toml ?? string.Empty);
            }
            catch (TomlLite.ParseException e)
            {
                errors?.Add($"{FileName}: {e.Message}");
                return store;
            }

            foreach (KeyValuePair<string, object> kv in root.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string[] key = kv.Key.Split(' ');
                if (!(kv.Value is Dictionary<string, object> t) || key.Length != 2 || !ModManifest.IsValidId(key[0])
                    || !SemVersion.TryParse(key[1], out SemVersion version)
                    || !(t.TryGetValue("game", out object g) && g is string gs && SemVersion.TryParse(gs, out SemVersion game))
                    || !(t.TryGetValue("hash", out object h) && h is string hash)
                    || !(t.TryGetValue("passed", out object p) && p is bool passed))
                {
                    errors?.Add($"{FileName}: [{kv.Key}] is not a valid entry and is ignored");
                    continue;
                }

                DateTime when = t.TryGetValue("checked", out object c) && c is string cs
                    && DateTime.TryParseExact(cs, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed)
                    ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
                    : DateTime.MinValue;
                store.Record(new ModVerificationResult
                {
                    Id = key[0],
                    Version = version,
                    ContentHash = hash,
                    Game = game,
                    Passed = passed,
                    CheckedUtc = when,
                    Failures = Strings(t, "failures"),
                    Log = Strings(t, "log"),
                });
            }

            return store;
        }

        static List<string> Strings(Dictionary<string, object> t, string key) =>
            t.TryGetValue(key, out object v) && v is IEnumerable<object> list
                ? list.OfType<string>().Take(ModVerification.MaxLines).ToList()
                : new List<string>();

        public static ModVerificationStore Load(string folder, List<string> errors = null)
        {
            string path = Path.Combine(folder, FileName);
            try
            {
                return File.Exists(path) ? Parse(File.ReadAllText(path, Encoding.UTF8), errors) : new ModVerificationStore();
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                errors?.Add($"{FileName}: {e.Message}");
                return new ModVerificationStore();
            }
        }

        public void Save(string folder)
        {
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, FileName);
            string temp = path + ".tmp";
            File.WriteAllText(temp, ToToml(), new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }
    }
}
