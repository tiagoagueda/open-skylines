using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>How a package fares in the enabled set (#406). Declared best first.</summary>
    public enum ModHealth
    {
        Ok,
        /// <summary>It loads, but something of it is left out or replaced by another package.</summary>
        Warning,
        /// <summary>It does not load, or stops the set from loading.</summary>
        Error,
    }

    /// <summary>What kind of problem a <see cref="ModProblem"/> is.</summary>
    public enum ModProblemKind
    {
        /// <summary>Its <c>game</c> range excludes this version across a breaking release.</summary>
        IncompatibleGame,
        /// <summary>Its <c>game</c> range ends before this version on the same line; the game still keeps to the range.</summary>
        UntestedGame,
        /// <summary>It needs a plugin API this game does not have.</summary>
        UnsupportedApi,
        /// <summary>A package it depends on is not installed.</summary>
        MissingDependency,
        /// <summary>A package it depends on is installed, but at no version in range.</summary>
        DependencyVersion,
        /// <summary>Its dependencies are installed, but cannot load themselves (their own dependencies, game ranges, conflicts).</summary>
        DependencyCannotLoad,
        /// <summary>Two enabled packages where one declares a <c>[conflicts]</c> entry against the other.</summary>
        DeclaredConflict,
        /// <summary>Two or more enabled packages provide the same content id; the last in load order wins.</summary>
        Overlap,
        /// <summary>A package or a file inside one cannot be read: a bad archive or manifest, a listed file that is missing or malformed.</summary>
        BrokenFile,
        /// <summary>A Lua or C# plugin failed to load or failed while running.</summary>
        PluginError,
        /// <summary>Content of a package (an asset, a preset, goods, services, an achievement) failed to load in the last game.</summary>
        ContentError,
        /// <summary>The set as a whole cannot load, for a reason none of the other problems explains.</summary>
        SetCannotLoad,
    }

    /// <summary>What a one-click fix does.</summary>
    public enum ModFixKind
    {
        /// <summary>Turn off <see cref="ModFix.Disable"/> (the package and the enabled packages that need it).</summary>
        Disable,
        /// <summary>Install or update the dependency <see cref="ModFix.PackageId"/> (the Content page offers what it can: the folder, a repository, #405).</summary>
        GetDependency,
        /// <summary>Keep <see cref="ModFix.PackageId"/> for an overlap and turn off the other packages that provide it (<see cref="ModFix.Disable"/>).</summary>
        ChooseWinner,
    }

    /// <summary>One suggested fix for a problem.</summary>
    public sealed class ModFix
    {
        public ModFixKind Kind { get; }

        /// <summary>The package the fix is about: the one to turn off, the dependency to get, or the overlap's winner.</summary>
        public string PackageId { get; }

        /// <summary>Enabled packages the fix turns off, sorted; empty for <see cref="ModFixKind.GetDependency"/>.</summary>
        public IReadOnlyList<string> Disable { get; }

        /// <summary>The button's label, for the player.</summary>
        public string Text { get; }

        /// <summary>For <see cref="ModFixKind.GetDependency"/>: the versions that would do (#410); any version otherwise.</summary>
        public VersionRange Range { get; set; } = VersionRange.Any;

        public ModFix(ModFixKind kind, string packageId, IReadOnlyList<string> disable, string text)
        {
            Kind = kind;
            PackageId = packageId;
            Disable = disable ?? Array.Empty<string>();
            Text = text;
        }

        public override string ToString() => Text;
    }

    /// <summary>One problem of the enabled set: what, which packages, why, and what to do about it.</summary>
    public sealed class ModProblem
    {
        public ModProblemKind Kind { get; }
        public ModHealth Severity { get; }

        /// <summary>Package ids involved, the one it is about first; empty when no package could be named (an unreadable file).</summary>
        public IReadOnlyList<string> Packages { get; }

        /// <summary>What it is about besides packages: the dependency id, the overlapping content id; empty otherwise.</summary>
        public string Subject { get; }

        /// <summary>In words for the player.</summary>
        public string Message { get; }

        public List<ModFix> Fixes { get; } = new List<ModFix>();

        public ModProblem(ModProblemKind kind, ModHealth severity, IReadOnlyList<string> packages, string message, string subject = "")
        {
            Kind = kind;
            Severity = severity;
            Packages = packages ?? Array.Empty<string>();
            Message = message;
            Subject = subject ?? string.Empty;
        }

        public override string ToString() => $"{Severity} {Kind} [{string.Join(", ", Packages)}]: {Message}";
    }

    /// <summary>A content id provided by more than one enabled package.</summary>
    public sealed class ModOverlap
    {
        /// <summary>What kind of content, in English (<see cref="ModOverlaps.EnglishKind"/>): "road preset".</summary>
        public string What { get; }
        public string Id { get; }

        /// <summary>The packages providing it, in load order: the last one wins.</summary>
        public IReadOnlyList<string> Providers { get; }

        public string Winner => Providers[Providers.Count - 1];

        /// <summary>The player chose its winner (#410, <c>GameSetup.LoadLast</c>): not a problem any more.</summary>
        public bool ChosenByPlayer { get; internal set; }

        public ModOverlap(string what, string id, IReadOnlyList<string> providers)
        {
            What = what;
            Id = id;
            Providers = providers;
        }

        public override string ToString() => $"{What} {Id}: {string.Join(", ", Providers)} (wins: {Winner})";
    }

    /// <summary>
    /// Content ids that packages provide in a shared namespace, so that a
    /// later package replaces an earlier one's (load order). Assets,
    /// achievements and plugins are named <c>package/id</c> and cannot
    /// overlap; road and rail presets can. Other content can add a source
    /// with <see cref="Register"/>.
    /// </summary>
    public static class ModOverlaps
    {
        /// <summary>One kind of content: its English name and the ids a package provides (null or empty when none).</summary>
        public delegate IEnumerable<string> IdsOf(ModPackage package, List<string> brokenFiles);

        static readonly List<(string What, IdsOf Ids)> s_Sources = new List<(string, IdsOf)>
        {
            (Translations.Mark("road or rail preset"), RoadPresetIds),
        };

        public static IReadOnlyList<(string What, IdsOf Ids)> Sources => s_Sources;

        /// <summary>Adds a kind of content to look for overlaps in (once per kind name).</summary>
        public static void Register(string englishWhat, IdsOf ids)
        {
            if (s_Sources.Any(s => s.What == englishWhat)) return;
            s_Sources.Add((englishWhat, ids));
        }

        /// <summary>Every content id provided by more than one of <paramref name="loadOrder"/>, sorted by kind then id.</summary>
        /// <param name="brokenFiles">Files that could not be read while looking, as "package: path: reason".</param>
        public static List<ModOverlap> Find(IReadOnlyList<ModPackage> loadOrder, List<string> brokenFiles = null)
        {
            var result = new List<ModOverlap>();
            foreach ((string what, IdsOf idsOf) in s_Sources)
            {
                var providers = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
                foreach (ModPackage package in loadOrder)
                {
                    IEnumerable<string> ids = idsOf(package, brokenFiles) ?? Enumerable.Empty<string>();
                    foreach (string id in ids.Distinct())
                    {
                        if (!providers.TryGetValue(id, out List<string> list)) providers[id] = list = new List<string>();
                        if (!list.Contains(package.Id)) list.Add(package.Id);
                    }
                }

                result.AddRange(providers.Where(p => p.Value.Count > 1).Select(p => new ModOverlap(what, p.Key, p.Value)));
            }

            return result;
        }

        /// <summary>The preset ids of the files a package lists under <c>roads</c>: each top-level table (RoadPresetFile).</summary>
        public static IEnumerable<string> RoadPresetIds(ModPackage package, List<string> brokenFiles)
        {
            var ids = new List<string>();
            foreach (string path in package.Manifest.Roads)
            {
                try
                {
                    if (!package.Exists(path)) continue; // reported as a missing listed file
                    foreach (KeyValuePair<string, object> entry in TomlLite.Parse(package.ReadText(path)))
                    {
                        if (entry.Value is Dictionary<string, object>) ids.Add(entry.Key);
                    }
                }
                catch (Exception e) when (e is TomlLite.ParseException || e is ModException)
                {
                    brokenFiles?.Add($"{package.Id}: {path}: {e.Message}");
                }
            }

            return ids;
        }
    }

    /// <summary>A failure while loading or running content, and the package it came from when known.</summary>
    public sealed class ModRuntimeError
    {
        /// <summary>The package it came from; null when no package could be named.</summary>
        public string PackageId { get; }

        /// <summary>Where it happened, in English: "assets", "plugins", "road presets".</summary>
        public string Area { get; }

        public string Message { get; }

        public ModRuntimeError(string packageId, string area, string message)
        {
            PackageId = packageId;
            Area = area ?? string.Empty;
            Message = message ?? string.Empty;
        }

        public override string ToString() => $"[{Area}] {PackageId ?? "?"}: {Message}";
    }

    /// <summary>
    /// Content errors of the last game started, attributed to their package,
    /// so the Content page shows them next to it, not only in the log (#406).
    /// Filled by <c>GameContent.StartGame</c> and by plugin hooks that fail
    /// while the game runs. Not simulation state: not saved, cleared when
    /// the next game starts. Safe to call from any thread.
    /// </summary>
    public static class ModRuntimeErrors
    {
        /// <summary>Keeps the list bounded when something fails every frame.</summary>
        public const int Limit = 500;

        static readonly object s_Lock = new object();
        static readonly List<ModRuntimeError> s_All = new List<ModRuntimeError>();

        /// <summary>A copy of the errors, oldest first.</summary>
        public static List<ModRuntimeError> All
        {
            get
            {
                lock (s_Lock) return new List<ModRuntimeError>(s_All);
            }
        }

        public static void Clear()
        {
            lock (s_Lock) s_All.Clear();
        }

        /// <summary>Records one error; the same error twice is kept once.</summary>
        public static void Record(string packageId, string area, string message)
        {
            var error = new ModRuntimeError(packageId, area, message);
            lock (s_Lock)
            {
                if (s_All.Count >= Limit) return;
                if (s_All.Any(e => e.PackageId == error.PackageId && e.Area == error.Area && e.Message == error.Message)) return;
                s_All.Add(error);
            }
        }

        /// <summary>Records messages that start with their package's id ("pkg: …", "pkg/asset: …"), working out which.</summary>
        public static void RecordAll(string area, IEnumerable<string> messages, IEnumerable<string> packageIds)
        {
            List<string> ids = packageIds.ToList();
            foreach (string message in messages ?? Enumerable.Empty<string>())
            {
                Record(Attribute(message, ids), area, message);
            }
        }

        /// <summary>
        /// The package a message names at its start: the longest id followed
        /// by ':', '/', ' ' or the end. Null when it names none.
        /// </summary>
        public static string Attribute(string message, IEnumerable<string> packageIds)
        {
            if (string.IsNullOrEmpty(message)) return null;
            string best = null;
            foreach (string id in packageIds)
            {
                if (string.IsNullOrEmpty(id) || !message.StartsWith(id, StringComparison.Ordinal)) continue;
                if (message.Length > id.Length && ":/ ".IndexOf(message[id.Length]) < 0) continue;
                if (best == null || id.Length > best.Length) best = id;
            }

            return best;
        }
    }

    /// <summary>What a package needs and what needs it, among the packages that would load.</summary>
    public sealed class ModDependencyTree
    {
        public string PackageId { get; }

        /// <summary>Its dependencies: the range asked, and the version that would be used (null when none fits; <see cref="Installed"/> says what there is).</summary>
        public List<(string Id, VersionRange Range, SemVersion? Used, string Installed)> Needs { get; } = new List<(string, VersionRange, SemVersion?, string)>();

        /// <summary>Packages that would load and depend on it directly, sorted.</summary>
        public List<string> NeededBy { get; } = new List<string>();

        /// <summary>Every package that would load and needs it, directly or through others, sorted: what stops working without it.</summary>
        public List<string> BreaksWithout { get; } = new List<string>();

        public ModDependencyTree(string packageId)
        {
            PackageId = packageId;
        }
    }

    /// <summary>The result of <see cref="ModDiagnostics.Diagnose"/>.</summary>
    public sealed class ModDiagnosis
    {
        /// <summary>The resolver's result for the enabled set (core packages and the enabled ones).</summary>
        public ModResolution Resolution { get; internal set; }

        /// <summary>
        /// The packages that would load, in load order when the set resolves;
        /// otherwise the best installed version of each requested package
        /// and of its dependencies, sorted by id.
        /// </summary>
        public IReadOnlyList<ModPackage> Active { get; internal set; } = Array.Empty<ModPackage>();

        /// <summary>The enabled (requested) package ids, core ones included.</summary>
        public IReadOnlyCollection<string> Requested { get; internal set; } = Array.Empty<string>();

        public List<ModProblem> Problems { get; } = new List<ModProblem>();
        public List<ModOverlap> Overlaps { get; } = new List<ModOverlap>();

        /// <summary>The worst severity of all problems.</summary>
        public ModHealth Overall => Problems.Count == 0 ? ModHealth.Ok : Problems.Max(p => p.Severity);

        public bool IsActive(string id) => Active.Any(p => p.Id == id);

        /// <summary>Problems naming the package, worst first.</summary>
        public IEnumerable<ModProblem> ProblemsOf(string id) => Problems.Where(p => p.Packages.Contains(id)).OrderByDescending(p => p.Severity);

        /// <summary>The worst severity among the package's problems; Ok when it has none.</summary>
        public ModHealth HealthOf(string id)
        {
            ModHealth worst = ModHealth.Ok;
            foreach (ModProblem p in Problems)
            {
                if (p.Severity > worst && p.Packages.Contains(id)) worst = p.Severity;
            }

            return worst;
        }

        internal readonly Dictionary<string, ModDependencyTree> Trees = new Dictionary<string, ModDependencyTree>(StringComparer.Ordinal);

        /// <summary>The package's dependency tree (<see cref="ModDiagnostics.Diagnose"/> fills one per installed package).</summary>
        public ModDependencyTree TreeOf(string id) => Trees.TryGetValue(id, out ModDependencyTree t) ? t : new ModDependencyTree(id);
    }

    /// <summary>
    /// Content troubleshooting (#406): looks at the enabled set the way the
    /// game would load it and lists what is wrong in a structured way: the
    /// kind of problem, the packages involved and one-click fixes. It covers
    /// what <see cref="ModResolver"/> refuses (game and API versions,
    /// dependencies, declared conflicts), content ids that several packages
    /// provide (<see cref="ModOverlaps"/>), files that cannot be read, and the
    /// errors of the last game (<see cref="ModRuntimeErrors"/>). Unity-free;
    /// the Content page draws it (<c>ContentHealthView</c>).
    /// </summary>
    public static class ModDiagnostics
    {
        /// <summary>
        /// Diagnoses the set of core packages plus <paramref name="enabledIds"/>.
        /// </summary>
        /// <param name="installed">Every installed package, all versions.</param>
        /// <param name="installErrors">Packages that could not be opened, from <see cref="ModPackage.OpenFolder"/>.</param>
        /// <param name="runtimeErrors">Errors of the last game (<see cref="ModRuntimeErrors.All"/>).</param>
        public static ModDiagnosis Diagnose(IReadOnlyCollection<ModPackage> installed, IEnumerable<string> enabledIds,
            IEnumerable<string> installErrors = null, IEnumerable<ModRuntimeError> runtimeErrors = null,
            SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null, IReadOnlyList<string> loadLast = null)
        {
            SemVersion game = gameVersion ?? GameVersion.Current;
            IReadOnlyList<string> apis = supportedApis ?? GameVersion.SupportedApis;
            var enabled = new HashSet<string>(enabledIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var byId = installed.GroupBy(p => p.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.Version).ToList(), StringComparer.Ordinal);

            var requested = new SortedSet<string>(installed.Where(p => p.Manifest.IsCore).Select(p => p.Id), StringComparer.Ordinal);
            foreach (string id in enabled.Where(byId.ContainsKey)) requested.Add(id);

            var d = new ModDiagnosis { Requested = requested.ToList() };
            d.Resolution = ModResolver.Resolve(installed, ModRequest.WithLoadLast(requested.Select(id => new ModRequest(id)), loadLast), game);
            d.Active = d.Resolution.Success ? d.Resolution.LoadOrder : BestGuess(requested, byId, installed, game, apis);

            foreach (string id in enabled.Where(id => !byId.ContainsKey(id)).OrderBy(id => id, StringComparer.Ordinal))
            {
                // Enabled in the settings but gone from the content folder: harmless, nothing loads; say so.
                d.Problems.Add(WithDisable(d, new ModProblem(ModProblemKind.MissingDependency, ModHealth.Warning, new[] { id },
                    Translations.T("{0} is enabled but no longer installed.", id), id), id, enabled, byId));
            }

            var brokenFiles = new List<string>();
            foreach (ModPackage p in d.Active)
            {
                PackageProblems(d, p, byId, installed, enabled, game, apis);
                ListedFiles(p, brokenFiles);
            }

            DeclaredConflicts(d, enabled);

            d.Overlaps.AddRange(ModOverlaps.Find(d.Active, brokenFiles));
            foreach (ModOverlap o in d.Overlaps)
            {
                List<string> optional = o.Providers.Where(id => !IsCore(byId, id)).ToList();
                if (optional.Count < 2) continue; // a package replacing the game's own content is what it is for
                if (loadLast != null && loadLast.Contains(o.Winner))
                {
                    o.ChosenByPlayer = true; // the player's choice, kept in the load order (#410)
                    continue;
                }

                var problem = new ModProblem(ModProblemKind.Overlap, ModHealth.Warning, o.Providers.Reverse().ToList(),
                    Translations.T("{0} and {1} both provide the {2} {3}; {4} wins because it loads last.",
                        string.Join(", ", o.Providers.Take(o.Providers.Count - 1)), o.Winner, Translations.T(o.What), o.Id, o.Winner), o.Id);
                foreach (string winner in optional.OrderBy(id => id, StringComparer.Ordinal))
                {
                    List<string> off = DisableSet(d, optional.Where(id => id != winner), enabled, byId);
                    if (off.Count == 0 || off.Contains(winner)) continue;
                    problem.Fixes.Add(new ModFix(ModFixKind.ChooseWinner, winner, off, Translations.T("Keep {0}", winner)));
                }

                d.Problems.Add(problem);
            }

            foreach (string broken in brokenFiles.Distinct())
            {
                string owner = ModRuntimeErrors.Attribute(broken, d.Active.Select(p => p.Id));
                d.Problems.Add(WithDisable(d, new ModProblem(ModProblemKind.BrokenFile, ModHealth.Warning,
                    owner == null ? Array.Empty<string>() : new[] { owner }, broken), owner, enabled, byId));
            }

            foreach (string error in installErrors ?? Enumerable.Empty<string>())
            {
                d.Problems.Add(new ModProblem(ModProblemKind.BrokenFile, ModHealth.Error, Array.Empty<string>(),
                    Translations.T("Could not be opened, so it is not listed: {0}", error)));
            }

            var activeIds = new HashSet<string>(d.Active.Select(p => p.Id), StringComparer.Ordinal);
            foreach (ModRuntimeError e in runtimeErrors ?? Enumerable.Empty<ModRuntimeError>())
            {
                // Errors of packages no longer in the set are history; errors no package claims stay visible.
                if (e.PackageId != null && !activeIds.Contains(e.PackageId)) continue;
                ModProblemKind kind = e.Area == "plugins" ? ModProblemKind.PluginError : ModProblemKind.ContentError;
                d.Problems.Add(WithDisable(d, new ModProblem(kind, ModHealth.Warning,
                    e.PackageId == null ? Array.Empty<string>() : new[] { e.PackageId },
                    Translations.T("In the last game: {0}", e.Message), e.Area), e.PackageId, enabled, byId));
            }

            if (!d.Resolution.Success && !d.Problems.Any(p => p.Severity == ModHealth.Error))
            {
                d.Problems.Add(new ModProblem(ModProblemKind.SetCannotLoad, ModHealth.Error, Array.Empty<string>(),
                    Translations.T("This set cannot load: {0}", string.Join(" ", d.Resolution.Errors))));
            }

            foreach (string id in byId.Keys)
            {
                d.Trees[id] = Tree(id, d, byId);
            }

            return d;
        }

        static bool IsCore(Dictionary<string, List<ModPackage>> byId, string id) =>
            byId.TryGetValue(id, out List<ModPackage> v) ? v[0].Manifest.IsCore : id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal);

        /// <summary>
        /// When the set does not resolve: the best version of each requested
        /// package (<see cref="ModCompatibility.Best"/>) and, through their
        /// dependencies, the newest installed version in range (or newest at all).
        /// </summary>
        static List<ModPackage> BestGuess(IEnumerable<string> requested, Dictionary<string, List<ModPackage>> byId, IReadOnlyCollection<ModPackage> installed, SemVersion game, IReadOnlyList<string> apis)
        {
            var chosen = new SortedDictionary<string, ModPackage>(StringComparer.Ordinal);
            var queue = new Queue<(string Id, VersionRange Range)>(requested.Select(id => (id, VersionRange.Any)));
            while (queue.Count > 0)
            {
                (string id, VersionRange range) = queue.Dequeue();
                if (chosen.ContainsKey(id) || !byId.TryGetValue(id, out List<ModPackage> versions)) continue;
                ModPackage pick = range == VersionRange.Any
                    ? ModCompatibility.Best(versions, installed, game, apis).Package
                    : versions.FirstOrDefault(v => range.Matches(v.Version)) ?? versions[0];
                chosen[id] = pick;
                foreach (KeyValuePair<string, VersionRange> dep in pick.Manifest.Dependencies.OrderBy(x => x.Key, StringComparer.Ordinal))
                {
                    queue.Enqueue((dep.Key, dep.Value));
                }
            }

            return chosen.Values.ToList();
        }

        static void PackageProblems(ModDiagnosis d, ModPackage p, Dictionary<string, List<ModPackage>> byId, IReadOnlyCollection<ModPackage> installed,
            HashSet<string> enabled, SemVersion game, IReadOnlyList<string> apis)
        {
            ModManifest m = p.Manifest;
            if (!m.Game.Matches(game))
            {
                if (m.Game.IsOutgrownBy(game))
                {
                    d.Problems.Add(WithDisable(d, new ModProblem(ModProblemKind.UntestedGame, ModHealth.Error, new[] { p.Id },
                        Translations.T("{0} is made for game versions {1}; this is {2}. Not known to break, but the game will not load it until its author marks it for this version.", p, m.Game.Text, game)), p.Id, enabled, byId));
                }
                else
                {
                    d.Problems.Add(WithDisable(d, new ModProblem(ModProblemKind.IncompatibleGame, ModHealth.Error, new[] { p.Id },
                        Translations.T("{0} works with game versions {1}, not {2}.", p, m.Game.Text, game)), p.Id, enabled, byId));
                }
            }

            if (m.Api.Length > 0 && !apis.Contains(m.Api))
            {
                d.Problems.Add(WithDisable(d, new ModProblem(ModProblemKind.UnsupportedApi, ModHealth.Error, new[] { p.Id },
                    Translations.T("{0} needs plugin API {1}; this game has {2}.", p, m.Api, string.Join(", ", apis))), p.Id, enabled, byId));
            }

            bool direct = false;
            foreach (KeyValuePair<string, VersionRange> dep in m.Dependencies.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                if (!byId.TryGetValue(dep.Key, out List<ModPackage> versions))
                {
                    direct = true;
                    var problem = new ModProblem(ModProblemKind.MissingDependency, ModHealth.Error, new[] { p.Id, dep.Key },
                        dep.Value == VersionRange.Any
                            ? Translations.T("{0} needs {1}, which is not installed.", p, dep.Key)
                            : Translations.T("{0} needs {1} {2}, which is not installed.", p, dep.Key, dep.Value.Text), dep.Key);
                    problem.Fixes.Add(new ModFix(ModFixKind.GetDependency, dep.Key, null, Translations.T("Get {0}", dep.Key)) { Range = dep.Value });
                    d.Problems.Add(WithDisable(d, problem, p.Id, enabled, byId));
                }
                else if (!versions.Any(v => dep.Value.Matches(v.Version)))
                {
                    direct = true;
                    var problem = new ModProblem(ModProblemKind.DependencyVersion, ModHealth.Error, new[] { p.Id, dep.Key },
                        Translations.T("{0} needs {1} {2}; installed: {3}.", p, dep.Key, dep.Value.Text,
                            string.Join(", ", versions.OrderBy(v => v.Version).Select(v => v.Version.ToString()))), dep.Key);
                    problem.Fixes.Add(new ModFix(ModFixKind.GetDependency, dep.Key, null, Translations.T("Get {0} {1}", dep.Key, dep.Value.Text)) { Range = dep.Value });
                    d.Problems.Add(WithDisable(d, problem, p.Id, enabled, byId));
                }
            }

            if (!direct && m.Dependencies.Count > 0)
            {
                ModResolution below = ModResolver.Resolve(installed, m.Dependencies.Select(x => new ModRequest(x.Key, x.Value)), game);
                if (!below.Success)
                {
                    d.Problems.Add(WithDisable(d, new ModProblem(ModProblemKind.DependencyCannotLoad, ModHealth.Error, new[] { p.Id },
                        Translations.T("A package {0} needs cannot load: {1}", p, string.Join(" ", below.Errors))), p.Id, enabled, byId));
                }
            }
        }

        static void DeclaredConflicts(ModDiagnosis d, HashSet<string> enabled)
        {
            var byId = d.Active.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var seen = new HashSet<(string, string)>();
            foreach (ModPackage a in d.Active.OrderBy(p => p.Id, StringComparer.Ordinal))
            {
                foreach (ModPackage b in d.Active.OrderBy(p => p.Id, StringComparer.Ordinal))
                {
                    if (a.Id == b.Id) continue;
                    if (!a.Manifest.Conflicts.TryGetValue(b.Id, out VersionRange range) || !range.Matches(b.Version)) continue;
                    (string, string) key = string.CompareOrdinal(a.Id, b.Id) < 0 ? (a.Id, b.Id) : (b.Id, a.Id);
                    if (!seen.Add(key)) continue;
                    var problem = new ModProblem(ModProblemKind.DeclaredConflict, ModHealth.Error, new[] { a.Id, b.Id },
                        Translations.T("{0} does not work together with {1} (its author says so).", a, b), b.Id);
                    foreach (string id in new[] { a.Id, b.Id })
                    {
                        AddDisable(d, problem, id, enabled, byId);
                    }

                    d.Problems.Add(problem);
                }
            }
        }

        static ModProblem WithDisable(ModDiagnosis d, ModProblem problem, string id, HashSet<string> enabled, Dictionary<string, List<ModPackage>> byId)
        {
            if (id != null) AddDisable(d, problem, id, enabled, byId);
            return problem;
        }

        static void AddDisable(ModDiagnosis d, ModProblem problem, string id, HashSet<string> enabled, Dictionary<string, List<ModPackage>> byId)
        {
            if (IsCore(byId, id)) return;
            List<string> off = DisableSet(d, new[] { id }, enabled, byId);
            if (off.Count == 0) return;
            List<string> others = off.Where(x => x != id).ToList();
            string text = others.Count == 0
                ? Translations.T("Disable {0}", id)
                : off.Contains(id)
                    ? Translations.T("Disable {0} and {1}, which need it", id, string.Join(", ", others))
                    : Translations.T("Disable {0}, which needs {1}", string.Join(", ", others), id);
            problem.Fixes.Add(new ModFix(ModFixKind.Disable, id, off, text));
        }

        /// <summary>
        /// What to turn off so that none of <paramref name="ids"/> loads: those
        /// that are enabled, and every enabled package that needs one of them
        /// (a disabled package still loads when an enabled one needs it).
        /// Sorted; empty when that would need turning off a core package.
        /// </summary>
        public static List<string> DisableSet(ModDiagnosis d, IEnumerable<string> ids, IEnumerable<string> enabled, Dictionary<string, List<ModPackage>> byId = null)
        {
            var on = new HashSet<string>(enabled, StringComparer.Ordinal);
            var off = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                if (on.Contains(id)) off.Add(id);
                foreach (string dependant in Dependants(d.Active, id))
                {
                    bool core = byId != null ? IsCore(byId, dependant) : dependant.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal);
                    if (core) return new List<string>();
                    if (on.Contains(dependant)) off.Add(dependant);
                }
            }

            return off.ToList();
        }

        /// <summary>Every package of <paramref name="set"/> that needs <paramref name="id"/>, directly or through others, sorted.</summary>
        public static List<string> Dependants(IEnumerable<ModPackage> set, string id)
        {
            List<ModPackage> packages = set.ToList();
            var found = new SortedSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            queue.Enqueue(id);
            while (queue.Count > 0)
            {
                string next = queue.Dequeue();
                foreach (ModPackage p in packages)
                {
                    if (p.Id != id && p.Manifest.Dependencies.ContainsKey(next) && found.Add(p.Id)) queue.Enqueue(p.Id);
                }
            }

            return found.ToList();
        }

        static ModDependencyTree Tree(string id, ModDiagnosis d, Dictionary<string, List<ModPackage>> byId)
        {
            var tree = new ModDependencyTree(id);
            ModPackage p = d.Active.FirstOrDefault(a => a.Id == id) ?? byId[id][0];
            foreach (KeyValuePair<string, VersionRange> dep in p.Manifest.Dependencies.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                ModPackage used = d.Active.FirstOrDefault(a => a.Id == dep.Key && dep.Value.Matches(a.Version));
                if (used == null && byId.TryGetValue(dep.Key, out List<ModPackage> vs)) used = vs.FirstOrDefault(v => dep.Value.Matches(v.Version));
                string installed = byId.TryGetValue(dep.Key, out List<ModPackage> all)
                    ? string.Join(", ", all.OrderBy(v => v.Version).Select(v => v.Version.ToString()))
                    : string.Empty;
                tree.Needs.Add((dep.Key, dep.Value, used?.Version, installed));
            }

            tree.NeededBy.AddRange(d.Active.Where(a => a.Id != id && a.Manifest.Dependencies.ContainsKey(id)).Select(a => a.Id).OrderBy(x => x, StringComparer.Ordinal));
            tree.BreaksWithout.AddRange(Dependants(d.Active, id));
            return tree;
        }

        /// <summary>Files the manifest lists that are not in the package.</summary>
        internal static void ListedFiles(ModPackage p, List<string> brokenFiles)
        {
            ModManifest m = p.Manifest;
            var lists = new (string Key, IReadOnlyList<string> Paths)[]
            {
                ("rulesets", m.Rulesets), ("scenarios", m.Scenarios), ("governance", m.Governance), ("policies", m.Policies), ("achievements", m.Achievements),
                ("tutorials", m.Tutorials), ("plugins", m.Plugins), ("roads", m.Roads),
                (OpenSkylines.Core.Transport.TransportContent.ManifestKey, OpenSkylines.Core.Transport.TransportContent.Files(m, new List<string>())),
            };
            foreach ((string key, IReadOnlyList<string> paths) in lists)
            {
                foreach (string path in paths)
                {
                    bool exists;
                    try
                    {
                        exists = p.Exists(path);
                    }
                    catch (ModException)
                    {
                        exists = false;
                    }

                    // In English like the loaders' own errors, and starting with the package id, which attributes it.
                    if (!exists) brokenFiles.Add($"{p.Id}: {path} is listed under {key} but is not in the package");
                }
            }
        }

        /// <summary>
        /// How a save's packages (<see cref="ModSetRecord"/>) differ from what
        /// is installed, one line per difference for the player (#377): missing,
        /// installed only at other versions, or installed but unable to load
        /// on this game version. Empty when the save opens as it was made.
        /// </summary>
        public static List<string> CompareWithSave(ModSetRecord record, IReadOnlyCollection<ModPackage> installed, SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null)
        {
            SemVersion game = gameVersion ?? GameVersion.Current;
            IReadOnlyList<string> apis = supportedApis ?? GameVersion.SupportedApis;
            var lines = new List<string>();
            foreach ((string id, SemVersion version) in record.Entries)
            {
                List<ModPackage> versions = installed.Where(p => p.Id == id).OrderBy(p => p.Version).ToList();
                ModPackage exact = versions.FirstOrDefault(p => p.Version == version);
                if (versions.Count == 0)
                {
                    lines.Add(Translations.T("{0} {1} is not installed.", id, version));
                }
                else if (exact == null)
                {
                    lines.Add(Translations.T("{0} {1} is not installed; installed: {2}.", id, version, string.Join(", ", versions.Select(v => v.Version.ToString()))));
                }
                else
                {
                    ModCompatibilityReport report = ModCompatibility.Check(exact, installed, game, apis);
                    if (report.State == ModCompatibilityState.Incompatible || report.State == ModCompatibilityState.Untested)
                    {
                        lines.Add(Translations.T("{0} {1} is installed but cannot load on this game version: {2}", id, version, string.Join(" ", report.Reasons)));
                    }
                }
            }

            return lines;
        }

        /// <summary>
        /// A plain-text report to attach to a bug report: game version,
        /// every installed package with its version, source and whether it is
        /// enabled, the problems, the overlaps and the end of the log. Paths
        /// are cut to file names, so it does not reveal the player's folders.
        /// </summary>
        public static string Report(ModDiagnosis d, IReadOnlyCollection<ModPackage> installed, IEnumerable<string> enabled, IEnumerable<string> recentLog = null, SemVersion? gameVersion = null)
        {
            var on = new HashSet<string>(enabled ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var sb = new StringBuilder();
            sb.Append("Open Skylines content report\n");
            sb.Append("Game version: ").Append(gameVersion ?? GameVersion.Current).Append('\n');
            sb.Append("Plugin APIs: ").Append(string.Join(", ", GameVersion.SupportedApis)).Append('\n');
            sb.Append("Overall: ").Append(d.Overall).Append('\n');
            sb.Append("\nPackages (id, version, state, source):\n");
            foreach (ModPackage p in installed.OrderBy(p => p.Manifest.IsCore ? 0 : 1).ThenBy(p => p.Id, StringComparer.Ordinal).ThenBy(p => p.Version))
            {
                bool loads = d.Active.Contains(p);
                string state = loads ? "loads" : p.Manifest.IsCore || on.Contains(p.Id) ? "enabled, other version" : "off";
                sb.Append("  ").Append(p.Id).Append(' ').Append(p.Version).Append("  ").Append(state)
                    .Append("  ").Append(p.Manifest.IsCore ? "game" : "content folder").Append(": ").Append(SafeName(p.Location))
                    .Append("  health ").Append(loads ? d.HealthOf(p.Id).ToString() : "-").Append('\n');
            }

            sb.Append("\nLoad order: ").Append(d.Resolution.Success ? string.Join(", ", d.Resolution.LoadOrder.Select(p => p.Id)) : "(does not resolve)").Append('\n');
            sb.Append("\nProblems (").Append(d.Problems.Count).Append("):\n");
            foreach (ModProblem p in d.Problems.OrderByDescending(p => p.Severity))
            {
                sb.Append("  ").Append(p).Append('\n');
            }

            if (d.Overlaps.Count > 0)
            {
                sb.Append("\nOverlaps:\n");
                foreach (ModOverlap o in d.Overlaps) sb.Append("  ").Append(o).Append('\n');
            }

            List<string> log = recentLog?.ToList() ?? new List<string>();
            if (log.Count > 0)
            {
                sb.Append("\nRecent log:\n");
                foreach (string line in log) sb.Append("  ").Append(line).Append('\n');
            }

            return sb.ToString();
        }

        static string SafeName(string location)
        {
            if (string.IsNullOrEmpty(location)) return string.Empty;
            if (location.StartsWith("memory:", StringComparison.Ordinal)) return location;
            return Path.GetFileName(location.TrimEnd('/', '\\'));
        }
    }

    /// <summary>
    /// Finds the package behind a problem by halves (#406): start from safe
    /// mode (only the game's own packages) to confirm the problem comes from
    /// content, then test half of the suspects at a time; the player says
    /// whether the problem is still there, and the suspects halve each round.
    /// Assumes one culprit. Dependencies of a tested package load with it
    /// (the resolver adds them), so a dependency can be the culprit even
    /// when it is not in <see cref="Testing"/>; the result names the package
    /// that brings it in.
    /// </summary>
    public sealed class ModBisect
    {
        List<string> m_Suspects;

        /// <summary>Packages that may still be the culprit, sorted.</summary>
        public IReadOnlyList<string> Suspects => m_Suspects;

        /// <summary>The packages to enable for the current round (the first half of the suspects).</summary>
        public IReadOnlyList<string> Testing { get; private set; }

        public int Round { get; private set; } = 1;

        /// <summary>One suspect left, or none (the problem was not in these packages).</summary>
        public bool Done => m_Suspects.Count <= 1;

        /// <summary>The package found, once <see cref="Done"/>; null when none of them was.</summary>
        public string Culprit => Done && m_Suspects.Count == 1 ? m_Suspects[0] : null;

        public ModBisect(IEnumerable<string> suspects)
        {
            m_Suspects = suspects.Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
            Next();
        }

        /// <summary>Records the result of the current round and picks the next half.</summary>
        /// <param name="problemPresent">Whether the problem still happened with <see cref="Testing"/> enabled.</param>
        public void Report(bool problemPresent)
        {
            if (Done) return;
            var testing = new HashSet<string>(Testing, StringComparer.Ordinal);
            m_Suspects = m_Suspects.Where(s => testing.Contains(s) == problemPresent).ToList();
            Round++;
            Next();
        }

        void Next()
        {
            Testing = Done ? m_Suspects.ToList() : m_Suspects.Take((m_Suspects.Count + 1) / 2).ToList();
        }
    }
}
