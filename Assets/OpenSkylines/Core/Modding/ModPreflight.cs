using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Localization;

namespace OpenSkylines.Core.Modding
{
    /// <summary>What is about to load, for <see cref="ModPreflight"/>.</summary>
    public enum ModPreflightKind
    {
        NewGame,
        SavedGame,
        /// <summary>A scenario, played or opened in the scenario editor.</summary>
        Scenario,
    }

    /// <summary>
    /// One package a save used that would load at another version, or not
    /// at all, after <see cref="ModPreflightResult.RecommendedRequests"/>.
    /// </summary>
    public sealed class ModSaveChange
    {
        public string Id { get; }

        /// <summary>The version the save was made with.</summary>
        public SemVersion Saved { get; }

        /// <summary>The installed version used instead; null when the package is left out.</summary>
        public SemVersion? Used { get; }

        /// <summary>The city's buildings and placed assets from this package (<see cref="ModContentUsage"/>); null when the save does not say.</summary>
        public (int Buildings, int Placed)? Usage { get; }

        public ModSaveChange(string id, SemVersion saved, SemVersion? used, (int Buildings, int Placed)? usage = null)
        {
            Id = id;
            Saved = saved;
            Used = used;
            Usage = usage;
        }

        /// <summary>What it means for the city, in words for the player.</summary>
        public string Meaning
        {
            get
            {
                if (Used.HasValue)
                {
                    return Translations.T("{0} {1} loads instead of {2}: what this city has from it stays, but may look or work differently.", Id, Used.Value, Saved);
                }

                if (Usage.HasValue)
                {
                    int buildings = Usage.Value.Buildings;
                    int placed = Usage.Value.Placed;
                    if (buildings == 0 && placed == 0)
                    {
                        return Translations.T("{0} {1} is left out; this city has no buildings or placed assets from it.", Id, Saved);
                    }

                    return Translations.T("{0} {1} is left out: {2} and {3} from it will be missing from this city.", Id, Saved,
                        Translations.N(buildings, "{0} building", "{0} buildings", buildings),
                        Translations.N(placed, "{0} placed asset", "{0} placed assets", placed));
                }

                return Translations.T("{0} {1} is left out: buildings, vehicles and anything else this city has from it will be missing.", Id, Saved);
            }
        }

        public override string ToString() => Used.HasValue ? $"{Id} {Saved} -> {Used}" : $"{Id} {Saved} -> (left out)";
    }

    /// <summary>The result of <see cref="ModPreflight"/>: what is wrong with the set about to load, and the best fix.</summary>
    public sealed class ModPreflightResult
    {
        public ModPreflightKind Kind { get; internal set; }

        /// <summary>The diagnosis of the set as asked (new games and scenarios; for a save, of its packages at any version).</summary>
        public ModDiagnosis Diagnosis { get; internal set; }

        /// <summary>Problems that stop the set from loading or leave content out, worst first; runtime errors of the last game are not among them.</summary>
        public List<ModProblem> Problems { get; } = new List<ModProblem>();

        /// <summary>For a save: how its packages differ from what is installed (<see cref="ModDiagnostics.CompareWithSave"/>).</summary>
        public List<string> SaveDifferences { get; } = new List<string>();

        /// <summary>The enabled community packages asked for (new games and scenarios).</summary>
        public IReadOnlyList<string> Enabled { get; internal set; } = Array.Empty<string>();

        /// <summary>
        /// New games and scenarios: the enabled set after the recommended fix,
        /// sorted (the smallest change found that makes the set load). Null
        /// when no change of the enabled set makes it load.
        /// </summary>
        public IReadOnlyList<string> RecommendedEnabled { get; internal set; }

        /// <summary>The packages the recommended fix turns off, sorted.</summary>
        public List<string> TurnsOff { get; } = new List<string>();

        /// <summary>
        /// Dependencies that are missing and that a repository or git source
        /// could provide (the caller's <c>canGet</c>): getting them is the
        /// better fix than turning their dependants off.
        /// </summary>
        public List<string> CanGet { get; } = new List<string>();

        /// <summary>
        /// For each id in <see cref="CanGet"/>, the versions that would do:
        /// a dependency's range, or any version that works on this game for a
        /// package whose installed versions do not (a version switch).
        /// </summary>
        public Dictionary<string, VersionRange> GetRanges { get; } = new Dictionary<string, VersionRange>(StringComparer.Ordinal);

        /// <summary>Why each id in <see cref="CanGet"/> is worth getting, for the player.</summary>
        public string GetReason(string id) =>
            !Enabled.Contains(id) || !GetRanges.TryGetValue(id, out VersionRange r) || r != VersionRange.Any
                ? Translations.T("Get {0}: it can be installed, and nothing needs to be turned off for it.", id)
                : Translations.T("Get a version of {0} that works on this game version, instead of turning it off.", id);

        internal void AddGet(string id, VersionRange range)
        {
            if (CanGet.Contains(id)) return;
            CanGet.Add(id);
            GetRanges[id] = range ?? VersionRange.Any;
        }

        /// <summary>Saves: the requests that open it with what is installed; null when it cannot be opened with what is installed.</summary>
        public IReadOnlyList<ModRequest> RecommendedRequests { get; internal set; }

        /// <summary>
        /// Saves: git packages now at another commit than the city was made
        /// with (#586, <see cref="ModGitRecord"/>): checking that commit out is
        /// a fix, like a version switch. Installed is the commit there now.
        /// </summary>
        public List<(string Id, string Commit, string Installed)> CheckOuts { get; } = new List<(string, string, string)>();

        /// <summary>Saves: the packages that would load at another version or not at all with <see cref="RecommendedRequests"/>.</summary>
        public List<ModSaveChange> SaveChanges { get; } = new List<ModSaveChange>();

        /// <summary>True when there is something to show the player before loading.</summary>
        public bool NeedsAttention => Problems.Count > 0 || SaveDifferences.Count > 0;

        /// <summary>True when a fix was found (and applying it makes the set load).</summary>
        public bool HasFix => Kind == ModPreflightKind.SavedGame ? RecommendedRequests != null : RecommendedEnabled != null;

        /// <summary>
        /// True when loading as asked works anyway (only warnings: content
        /// left out or replaced, not a set that cannot load), so the player
        /// may go on without a fix.
        /// </summary>
        public bool CanContinueAnyway { get; internal set; }

        /// <summary>The problems grouped by the package they are about (an empty key for those no package claims), ids sorted.</summary>
        public List<(string Package, List<ModProblem> Problems)> ByPackage() =>
            Problems.GroupBy(p => p.Packages.Count > 0 ? p.Packages[0] : string.Empty)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (g.Key, g.ToList()))
                .ToList();
    }

    /// <summary>
    /// The content pre-flight (#410): before a new game, a saved game or a
    /// scenario loads, diagnoses exactly the set that would load
    /// (<see cref="ModDiagnostics"/>; for a save, its recorded set against
    /// what is installed) and works out the best fix: the smallest change
    /// that makes the set load. Getting a missing dependency is preferred
    /// over turning anything off when it can be got; nothing the save uses
    /// is turned off without saying what will be lost. Unity-free; the start
    /// and load paths (<c>GameFlow</c>) call it and the pre-flight dialog
    /// draws it.
    /// </summary>
    public static class ModPreflight
    {
        /// <summary>Most fixing rounds; each turns at least one package off, so this bounds the search.</summary>
        const int MaxRounds = 64;

        /// <summary>
        /// A new game or a scenario on core packages plus <paramref name="enabledIds"/>.
        /// </summary>
        /// <param name="installed">Every installed package, all versions.</param>
        /// <param name="canGet">Whether a version of a package in the range can be installed or updated to from a repository or git source (null: never).</param>
        public static ModPreflightResult ForSet(ModPreflightKind kind, IReadOnlyCollection<ModPackage> installed, IEnumerable<string> enabledIds,
            Func<string, VersionRange, bool> canGet = null, SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null,
            IReadOnlyList<string> loadLast = null)
        {
            List<string> enabled = (enabledIds ?? Enumerable.Empty<string>()).Distinct().OrderBy(id => id, StringComparer.Ordinal).ToList();
            var result = new ModPreflightResult { Kind = kind, Enabled = enabled };
            result.Diagnosis = ModDiagnostics.Diagnose(installed, enabled, null, null, gameVersion, supportedApis, loadLast);
            result.Problems.AddRange(Relevant(result.Diagnosis));

            // Overlaps the player has not settled (#410): the dialog asks which package wins; the choice is kept in the load order.
            result.Problems.AddRange(result.Diagnosis.Problems.Where(p => p.Kind == ModProblemKind.Overlap));
            result.CanContinueAnyway = result.Diagnosis.Resolution.Success;
            if (result.Problems.Count == 0)
            {
                result.RecommendedEnabled = enabled;
                return result;
            }

            if (canGet != null)
            {
                foreach (ModProblem p in result.Problems)
                {
                    switch (p.Kind)
                    {
                        case ModProblemKind.MissingDependency:
                        case ModProblemKind.DependencyVersion:
                        {
                            // Install it, or switch it to a version in range.
                            VersionRange range = p.Fixes.FirstOrDefault(f => f.Kind == ModFixKind.GetDependency)?.Range ?? VersionRange.Any;
                            if (p.Subject.Length > 0 && canGet(p.Subject, range)) result.AddGet(p.Subject, range);
                            break;
                        }
                        case ModProblemKind.IncompatibleGame:
                        case ModProblemKind.UntestedGame:
                        case ModProblemKind.UnsupportedApi:
                        {
                            // A version switch: another version of the package itself may work on this game.
                            string id = p.Packages.Count > 0 ? p.Packages[0] : null;
                            if (id != null && !id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal) && canGet(id, VersionRange.Any)) result.AddGet(id, VersionRange.Any);
                            break;
                        }
                    }
                }
            }

            result.CanGet.Sort(StringComparer.Ordinal);
            result.RecommendedEnabled = SmallestFix(installed, enabled, gameVersion, supportedApis);
            if (result.RecommendedEnabled != null)
            {
                result.TurnsOff.AddRange(enabled.Except(result.RecommendedEnabled).OrderBy(id => id, StringComparer.Ordinal));
            }

            return result;
        }

        /// <summary>
        /// A saved game: its recorded packages (<see cref="ModSetRecord"/>)
        /// against what is installed. The recommended way to open it uses
        /// each recorded package at its version, else the best installed
        /// version of it, else leaves it out, and says so for each one.
        /// </summary>
        /// <param name="usage">How much of the city comes from each package (<see cref="ModContentUsage.FromSave"/>); null for an older save.</param>
        public static ModPreflightResult ForSave(ModSetRecord record, IReadOnlyCollection<ModPackage> installed,
            Func<string, VersionRange, bool> canGet = null, SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null,
            ModContentUsage usage = null, ModGitRecord git = null, Func<string, string> installedCommit = null)
        {
            (int, int)? UsageOf(string id) => usage == null ? ((int, int)?)null : usage.Of(id);
            SemVersion game = gameVersion ?? GameVersion.Current;
            IReadOnlyList<string> apis = supportedApis ?? GameVersion.SupportedApis;
            var result = new ModPreflightResult { Kind = ModPreflightKind.SavedGame };
            result.SaveDifferences.AddRange(ModDiagnostics.CompareWithSave(record, installed, game, apis));

            // Git packages that moved on since the city was saved (#586).
            if (git != null && installedCommit != null)
            {
                foreach ((string id, string url, string commit) in git.Entries)
                {
                    string now = installedCommit(id);
                    if (string.IsNullOrEmpty(now) || string.Equals(now, commit, StringComparison.OrdinalIgnoreCase)) continue;
                    result.CheckOuts.Add((id, commit, now));
                    result.SaveDifferences.Add(Translations.T("{0} is installed from git at commit {1}; this city was made with commit {2}.",
                        id, GitAddress.Short(now), GitAddress.Short(commit)));
                }
            }
            ModResolution exact = ModResolver.Resolve(installed, record.ToRequests(), game);
            List<string> community = record.Entries.Select(e => e.Id).Where(id => !id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal)).ToList();
            result.Diagnosis = ModDiagnostics.Diagnose(installed, community, null, null, game, apis);

            if (exact.Success && result.SaveDifferences.Count == 0)
            {
                result.RecommendedRequests = record.ToRequests().ToList();
                result.CanContinueAnyway = true;
                return result;
            }

            foreach (string error in exact.Errors)
            {
                result.Problems.Add(new ModProblem(ModProblemKind.SetCannotLoad, ModHealth.Error, Array.Empty<string>(), error));
            }

            var byId = installed.GroupBy(p => p.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var requests = new List<ModRequest>();
            int place = 0;
            foreach ((string id, SemVersion version) in record.Entries)
            {
                place++; // the save's load order (#410)
                if (!byId.TryGetValue(id, out List<ModPackage> versions))
                {
                    result.SaveChanges.Add(new ModSaveChange(id, version, null, UsageOf(id)));
                    VersionRange exactly = VersionRange.Parse("=" + version);
                    if (canGet != null && canGet(id, exactly)) result.AddGet(id, exactly);
                    else if (canGet != null && canGet(id, VersionRange.Any)) result.AddGet(id, VersionRange.Any);
                    continue;
                }

                ModPackage same = versions.FirstOrDefault(v => v.Version == version);
                if (same != null && Loads(same, installed, game, apis))
                {
                    requests.Add(ModRequest.Exactly(id, version, place));
                    continue;
                }

                ModCompatibilityReport best = ModCompatibility.Best(versions, installed, game, apis);
                if (best != null && best.State == ModCompatibilityState.Compatible)
                {
                    requests.Add(ModRequest.Exactly(id, best.Package.Version, place));
                    result.SaveChanges.Add(new ModSaveChange(id, version, best.Package.Version));
                }
                else
                {
                    result.SaveChanges.Add(new ModSaveChange(id, version, null, UsageOf(id)));
                    if (canGet != null && canGet(id, VersionRange.Any)) result.AddGet(id, VersionRange.Any);
                }
            }

            result.CanGet.Sort(StringComparer.Ordinal);
            ModResolution relaxed = ModResolver.Resolve(installed, requests, game);
            if (relaxed.Success)
            {
                result.RecommendedRequests = requests;
            }
            else
            {
                foreach (string error in relaxed.Errors.Where(e => !exact.Errors.Contains(e)))
                {
                    result.Problems.Add(new ModProblem(ModProblemKind.SetCannotLoad, ModHealth.Error, Array.Empty<string>(), error));
                }
            }

            // Opening the save exactly as recorded only works when it resolves; differences alone (none here) would not stop it.
            result.CanContinueAnyway = exact.Success;
            return result;
        }

        /// <summary>
        /// A multiplayer start (#410 on top of the #377 handshake): the set is
        /// the one every machine agreed on, so there is nothing to fix here;
        /// it only says what is wrong before the start fails.
        /// <see cref="ModPreflightResult.NeedsAttention"/> is true only when
        /// the requests do not resolve.
        /// </summary>
        public static ModPreflightResult ForRequests(IReadOnlyCollection<ModPackage> installed, IEnumerable<ModRequest> requests,
            SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null)
        {
            List<ModRequest> asked = (requests ?? Enumerable.Empty<ModRequest>()).ToList();
            var result = new ModPreflightResult { Kind = ModPreflightKind.NewGame };
            List<string> community = asked.Select(q => q.Id).Where(id => !id.StartsWith(ModManifest.CorePrefix, StringComparison.Ordinal)).Distinct().ToList();
            result.Enabled = community;
            result.Diagnosis = ModDiagnostics.Diagnose(installed, community, null, null, gameVersion, supportedApis);
            ModResolution resolution = ModResolver.Resolve(installed, asked, gameVersion);
            result.CanContinueAnyway = resolution.Success;
            if (!resolution.Success)
            {
                result.Problems.AddRange(Relevant(result.Diagnosis));
                foreach (string error in resolution.Errors.Where(e => result.Problems.All(p => p.Message != e)))
                {
                    result.Problems.Add(new ModProblem(ModProblemKind.SetCannotLoad, ModHealth.Error, Array.Empty<string>(), error));
                }
            }

            return result;
        }

        static bool Loads(ModPackage package, IReadOnlyCollection<ModPackage> installed, SemVersion game, IReadOnlyList<string> apis)
        {
            ModCompatibilityState state = ModCompatibility.Check(package, installed, game, apis).State;
            return state == ModCompatibilityState.Compatible;
        }

        /// <summary>The problems a pre-flight shows: errors, and warnings about content left out; not the last game's runtime errors, nor overlaps (by design).</summary>
        static IEnumerable<ModProblem> Relevant(ModDiagnosis d) =>
            d.Problems.Where(p => p.Severity == ModHealth.Error && p.Kind != ModProblemKind.PluginError && p.Kind != ModProblemKind.ContentError)
                .OrderByDescending(p => p.Severity)
                .ThenBy(p => p.Kind)
                .ThenBy(p => p.Packages.Count > 0 ? p.Packages[0] : string.Empty, StringComparer.Ordinal);

        /// <summary>
        /// The enabled set after turning off as little as possible, round by
        /// round: each round takes the first remaining error and applies its
        /// cheapest "disable" fix (fewest packages, then by id). Null when an
        /// error has no such fix (it needs a core package turned off, or a
        /// package that is missing altogether).
        /// </summary>
        public static IReadOnlyList<string> SmallestFix(IReadOnlyCollection<ModPackage> installed, IEnumerable<string> enabledIds,
            SemVersion? gameVersion = null, IReadOnlyList<string> supportedApis = null)
        {
            var current = new SortedSet<string>(enabledIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            for (int round = 0; round < MaxRounds; round++)
            {
                ModDiagnosis d = ModDiagnostics.Diagnose(installed, current, null, null, gameVersion, supportedApis);
                ModProblem first = Relevant(d).FirstOrDefault();
                if (first == null) return current.ToList();
                ModFix fix = first.Fixes
                    .Where(f => (f.Kind == ModFixKind.Disable || f.Kind == ModFixKind.ChooseWinner) && f.Disable.Count > 0 && f.Disable.All(current.Contains))
                    .OrderBy(f => f.Disable.Count)
                    .ThenBy(f => string.Join(",", f.Disable), StringComparer.Ordinal)
                    .FirstOrDefault();
                if (fix == null)
                {
                    // Enabled but no longer installed: dropping it is harmless and always right.
                    if (first.Packages.Count == 1 && current.Contains(first.Packages[0]) && !installed.Any(p => p.Id == first.Packages[0]))
                    {
                        current.Remove(first.Packages[0]);
                        continue;
                    }

                    return null;
                }

                foreach (string id in fix.Disable) current.Remove(id);
            }

            return null;
        }
    }
}
