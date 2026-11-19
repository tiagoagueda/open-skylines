using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace OpenSkylines.Core.Modding
{
    /// <summary>One package the player (or a save, or a scenario) asks to load.</summary>
    public readonly struct ModRequest
    {
        public readonly string Id;
        public readonly VersionRange Range;

        public ModRequest(string id, VersionRange range = null)
        {
            Id = id;
            Range = range ?? VersionRange.Any;
        }

        public static ModRequest Exactly(string id, SemVersion version) => new ModRequest(id, VersionRange.Parse("=" + version));

        public override string ToString() => Range == VersionRange.Any ? Id : $"{Id} {Range}";
    }

    /// <summary>The outcome of resolving a set of requests.</summary>
    public sealed class ModResolution
    {
        public bool Success => Errors.Count == 0;

        /// <summary>Packages to load, dependencies before the packages that need them.</summary>
        public IReadOnlyList<ModPackage> LoadOrder { get; internal set; } = Array.Empty<ModPackage>();

        /// <summary>Why the set cannot be loaded, in words for the player.</summary>
        public List<string> Errors { get; } = new List<string>();

        /// <summary>
        /// Kinds of content loaded beyond the game's own (core.*) packages.
        /// Achievements check this against the kinds each one allows; None
        /// means an unmodded game.
        /// </summary>
        public ModKind ModdedKinds => LoadOrder.Where(p => !p.Manifest.IsCore).Aggregate(ModKind.None, (k, p) => k | p.Manifest.Kind);

        /// <summary>True when any loaded package runs unsandboxed C#.</summary>
        public bool HasCSharp => LoadOrder.Any(p => (p.Manifest.Kind & ModKind.CSharp) != 0);

        /// <summary>The exact set, to store in a save.</summary>
        public ModSetRecord ToRecord() => new ModSetRecord(LoadOrder.Select(p => (p.Id, p.Version)));
    }

    /// <summary>
    /// Picks one version of each requested package and of everything they
    /// depend on, like a package manager: every dependency range, game version
    /// range and API version must hold, and no two chosen packages may conflict.
    /// Prefers the newest version that works, backtracking when a choice leads
    /// to a dead end. The result is the same for the same inputs, whatever
    /// order the packages were found in.
    /// </summary>
    public static class ModResolver
    {
        /// <summary>Gives up on pathological sets rather than search forever.</summary>
        const int MaxSteps = 100_000;

        public static ModResolution Resolve(IEnumerable<ModPackage> available, IEnumerable<ModRequest> requests, SemVersion? gameVersion = null)
        {
            SemVersion game = gameVersion ?? GameVersion.Current;
            var byId = available
                .GroupBy(p => p.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.Version).ThenBy(p => p.Location, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

            var pending = new List<Requirement>();
            foreach (ModRequest r in requests.OrderBy(r => r.Id, StringComparer.Ordinal))
            {
                pending.Add(new Requirement(r.Id, r.Range, null));
            }

            var solver = new Solver(byId, game);
            var chosen = new Dictionary<string, ModPackage>(StringComparer.Ordinal);
            var result = new ModResolution();
            if (!solver.Solve(chosen, pending, 0))
            {
                result.Errors.AddRange(solver.Errors.Count > 0 ? solver.Errors : new List<string> { "These packages cannot be loaded together." });
                return result;
            }

            result.LoadOrder = TopologicalOrder(chosen);
            return result;
        }

        readonly struct Requirement
        {
            public readonly string Id;
            public readonly VersionRange Range;
            public readonly ModPackage RequiredBy;

            public Requirement(string id, VersionRange range, ModPackage requiredBy)
            {
                Id = id;
                Range = range;
                RequiredBy = requiredBy;
            }

            public string Who => RequiredBy == null ? "You asked for" : $"{RequiredBy} needs";
        }

        sealed class Solver
        {
            readonly Dictionary<string, List<ModPackage>> m_ById;
            readonly SemVersion m_Game;
            int m_Steps;
            int m_ErrorDepth = -1;

            /// <summary>Reasons from the deepest dead end reached, the most useful to show.</summary>
            public List<string> Errors { get; } = new List<string>();

            public Solver(Dictionary<string, List<ModPackage>> byId, SemVersion game)
            {
                m_ById = byId;
                m_Game = game;
            }

            void Fail(int depth, string message)
            {
                if (depth > m_ErrorDepth)
                {
                    m_ErrorDepth = depth;
                    Errors.Clear();
                }

                if (depth == m_ErrorDepth && !Errors.Contains(message))
                {
                    Errors.Add(message);
                }
            }

            public bool Solve(Dictionary<string, ModPackage> chosen, List<Requirement> pending, int depth)
            {
                if (++m_Steps > MaxSteps)
                {
                    Fail(int.MaxValue, "Too many combinations to try; remove some packages and try again.");
                    return false;
                }

                if (pending.Count == 0)
                {
                    return true;
                }

                Requirement req = pending[0];
                var rest = pending.GetRange(1, pending.Count - 1);

                if (chosen.TryGetValue(req.Id, out ModPackage already))
                {
                    if (req.Range.Matches(already.Version))
                    {
                        return Solve(chosen, rest, depth);
                    }

                    Fail(depth, $"{req.Who} {req.Id} {req.Range}, but {already} is already chosen.");
                    return false;
                }

                if (!m_ById.TryGetValue(req.Id, out List<ModPackage> versions))
                {
                    Fail(depth, $"{req.Who} {req.Id}, which is not installed.");
                    return false;
                }

                bool anyInRange = false;
                foreach (ModPackage candidate in versions)
                {
                    if (!req.Range.Matches(candidate.Version))
                    {
                        continue;
                    }

                    anyInRange = true;
                    if (!Acceptable(candidate, chosen, rest, depth))
                    {
                        continue;
                    }

                    chosen[candidate.Id] = candidate;
                    var next = new List<Requirement>(rest);
                    foreach (KeyValuePair<string, VersionRange> dep in candidate.Manifest.Dependencies.OrderBy(d => d.Key, StringComparer.Ordinal))
                    {
                        next.Add(new Requirement(dep.Key, dep.Value, candidate));
                    }

                    if (Solve(chosen, next, depth + 1))
                    {
                        return true;
                    }

                    chosen.Remove(candidate.Id);
                }

                if (!anyInRange)
                {
                    string have = string.Join(", ", versions.Select(v => v.Version.ToString()));
                    Fail(depth, $"{req.Who} {req.Id} {req.Range}; installed: {have}.");
                }

                return false;
            }

            bool Acceptable(ModPackage candidate, Dictionary<string, ModPackage> chosen, List<Requirement> pending, int depth)
            {
                ModManifest m = candidate.Manifest;
                if (!m.Game.Matches(m_Game))
                {
                    Fail(depth, $"{candidate} works with game versions {m.Game}, not {m_Game}.");
                    return false;
                }

                if (m.Api.Length > 0 && Array.IndexOf(GameVersion.SupportedApis, m.Api) < 0)
                {
                    Fail(depth, $"{candidate} needs plugin API {m.Api}, which this game version does not have.");
                    return false;
                }

                foreach (Requirement r in pending)
                {
                    if (r.Id == candidate.Id && !r.Range.Matches(candidate.Version))
                    {
                        Fail(depth, $"{r.Who} {r.Id} {r.Range}, which {candidate} is not.");
                        return false;
                    }
                }

                foreach (ModPackage other in chosen.Values)
                {
                    if (m.Conflicts.TryGetValue(other.Id, out VersionRange range) && range.Matches(other.Version))
                    {
                        Fail(depth, $"{candidate} conflicts with {other}.");
                        return false;
                    }

                    if (other.Manifest.Conflicts.TryGetValue(m.Id, out range) && range.Matches(candidate.Version))
                    {
                        Fail(depth, $"{other} conflicts with {candidate}.");
                        return false;
                    }

                    if (other.Manifest.Dependencies.TryGetValue(m.Id, out range) && !range.Matches(candidate.Version))
                    {
                        Fail(depth, $"{other} needs {m.Id} {range}, which {candidate} is not.");
                        return false;
                    }
                }

                return true;
            }
        }

        /// <summary>
        /// Dependencies first. Among packages free to go next, the game's own
        /// (core.*) go first, then by id, so the order never depends on the file
        /// system.
        /// </summary>
        static List<ModPackage> TopologicalOrder(Dictionary<string, ModPackage> chosen)
        {
            var order = new List<ModPackage>();
            var placed = new HashSet<string>(StringComparer.Ordinal);
            var remaining = chosen.Values.ToList();
            while (remaining.Count > 0)
            {
                ModPackage next = remaining
                    .Where(p => p.Manifest.Dependencies.Keys.All(placed.Contains))
                    .OrderBy(p => p.Manifest.IsCore ? 0 : 1)
                    .ThenBy(p => p.Id, StringComparer.Ordinal)
                    .FirstOrDefault();
                if (next == null)
                {
                    throw new ModException("Dependency cycle between " + string.Join(", ", remaining.Select(p => p.Id)));
                }

                order.Add(next);
                placed.Add(next.Id);
                remaining.Remove(next);
            }

            return order;
        }
    }

    /// <summary>
    /// The exact packages and versions a save or a multiplayer game uses, in
    /// load order. Stored as one line per package ("core.rules 1.0.0"), so a
    /// save opens with what it needs or says what is missing.
    /// </summary>
    public sealed class ModSetRecord
    {
        public IReadOnlyList<(string Id, SemVersion Version)> Entries { get; }

        public ModSetRecord(IEnumerable<(string Id, SemVersion Version)> entries)
        {
            Entries = entries.ToList();
        }

        public string Serialise()
        {
            var sb = new StringBuilder();
            foreach ((string id, SemVersion version) in Entries)
            {
                sb.Append(id).Append(' ').Append(version).Append('\n');
            }

            return sb.ToString();
        }

        public static ModSetRecord Deserialise(string text)
        {
            var entries = new List<(string, SemVersion)>();
            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                string[] parts = line.Split(' ');
                if (parts.Length != 2 || !ModManifest.IsValidId(parts[0]) || !SemVersion.TryParse(parts[1], out SemVersion v))
                {
                    throw new ModException($"bad mod list entry '{line}'");
                }

                entries.Add((parts[0], v));
            }

            return new ModSetRecord(entries);
        }

        /// <summary>Requests that pin every package to its recorded version.</summary>
        public IEnumerable<ModRequest> ToRequests() => Entries.Select(e => ModRequest.Exactly(e.Id, e.Version));

        /// <summary>Recorded packages not installed at their exact version, in words for the player.</summary>
        public List<string> Missing(IEnumerable<ModPackage> available)
        {
            var have = new HashSet<(string, SemVersion)>(available.Select(p => (p.Id, p.Version)));
            return Entries.Where(e => !have.Contains((e.Id, e.Version))).Select(e => $"{e.Id} {e.Version}").ToList();
        }
    }
}
