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

        /// <summary>
        /// Where it goes in the load order among packages free to go at the
        /// same point (#410): lower first, then by id; dependencies still load
        /// before what needs them. 0 for no preference. A save asks for its
        /// recorded order; a package the player chose as an overlap's winner
        /// asks to load last (<see cref="LoadLastOrder"/>).
        /// </summary>
        public readonly int Order;

        /// <summary>The order of the player's chosen winners: after every package with no preference.</summary>
        public const int LoadLastOrder = 1_000_000;

        public ModRequest(string id, VersionRange range = null, int order = 0)
        {
            Id = id;
            Range = range ?? VersionRange.Any;
            Order = order;
        }

        public static ModRequest Exactly(string id, SemVersion version, int order = 0) => new ModRequest(id, VersionRange.Parse("=" + version), order);

        /// <summary>
        /// Requests with the player's overlap winners (<paramref name="loadLast"/>,
        /// in the order chosen, the last wins) asked to load after the others.
        /// </summary>
        public static List<ModRequest> WithLoadLast(IEnumerable<ModRequest> requests, IReadOnlyList<string> loadLast)
        {
            if (loadLast == null || loadLast.Count == 0) return requests.ToList();
            return requests.Select(r =>
            {
                int at = -1;
                for (int i = 0; i < loadLast.Count; i++) if (loadLast[i] == r.Id) at = i;
                return at < 0 ? r : new ModRequest(r.Id, r.Range, LoadLastOrder + at);
            }).ToList();
        }

        /// <summary>
        /// What a game loads when nobody chose: the game's own (core.*)
        /// packages and those the player switched on, never one merely
        /// installed (#514: nothing in a package runs until it is switched on).
        /// </summary>
        public static List<ModRequest> Enabled(IEnumerable<ModPackage> installed, IEnumerable<string> enabledIds)
        {
            var enabled = new HashSet<string>(enabledIds ?? Array.Empty<string>(), StringComparer.Ordinal);
            return installed
                .Where(p => p.Manifest.IsCore || enabled.Contains(p.Id))
                .Select(p => p.Id)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .Select(id => new ModRequest(id))
                .ToList();
        }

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
            if (!solver.Solve(chosen, pending))
            {
                result.Errors.AddRange(solver.Errors.Count > 0 ? solver.Errors : new List<string> { "These packages cannot be loaded together." });
                return result;
            }

            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ModRequest r in requests)
            {
                if (r.Order != 0 && (!order.TryGetValue(r.Id, out int had) || r.Order > had)) order[r.Id] = r.Order;
            }

            result.LoadOrder = TopologicalOrder(chosen, order);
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

            /// <summary>One package being decided: which requirement, which of its versions is tried now.</summary>
            sealed class Choice
            {
                public int Position;   // index of the requirement in the pending list
                public int End;        // length of the pending list before this choice added dependencies
                public int Depth;
                public List<ModPackage> Versions;
                public int Next;       // next version to try
                public bool AnyInRange;
                public ModPackage Current;
            }

            /// <summary>
            /// Works through the requirements in order, the same search as a
            /// recursive one, but with its own stack of choices (#516): a
            /// satisfied requirement only moves on, and a long chain of
            /// dependencies cannot overflow the call stack. The pending list
            /// is shared: a choice appends its package's dependencies, and
            /// undoing it cuts them off again.
            /// </summary>
            public bool Solve(Dictionary<string, ModPackage> chosen, List<Requirement> pending)
            {
                var items = new List<Requirement>(pending.Count);
                foreach (Requirement r in pending) AddPending(items, r);
                var choices = new Stack<Choice>();
                int position = 0;
                int depth = 0;
                while (true)
                {
                    if (++m_Steps > MaxSteps)
                    {
                        Fail(int.MaxValue, "Too many combinations to try; remove some packages and try again.");
                        return false;
                    }

                    if (position == items.Count)
                    {
                        return true;
                    }

                    Requirement req = items[position];
                    if (chosen.TryGetValue(req.Id, out ModPackage already))
                    {
                        if (req.Range.Matches(already.Version))
                        {
                            position++;
                            continue;
                        }

                        Fail(depth, $"{req.Who} {req.Id} {req.Range}, but {already} is already chosen.");
                    }
                    else if (!m_ById.TryGetValue(req.Id, out List<ModPackage> versions))
                    {
                        Fail(depth, $"{req.Who} {req.Id}, which is not installed.");
                    }
                    else
                    {
                        choices.Push(new Choice { Position = position, End = items.Count, Depth = depth, Versions = versions });
                    }

                    // Try the next version of the innermost open choice; a choice out of versions is undone.
                    while (true)
                    {
                        if (choices.Count == 0)
                        {
                            return false;
                        }

                        Choice c = choices.Peek();
                        if (c.Current != null)
                        {
                            Unchoose(chosen, c.Current);
                            c.Current = null;
                            TruncatePending(items, c.End);
                        }

                        if (TryNext(c, chosen, items))
                        {
                            position = c.Position + 1;
                            depth = c.Depth + 1;
                            break;
                        }

                        if (!c.AnyInRange)
                        {
                            Requirement r = items[c.Position];
                            string have = string.Join(", ", c.Versions.Select(v => v.Version.ToString()));
                            Fail(c.Depth, $"{r.Who} {r.Id} {r.Range}; installed: {have}.");
                        }

                        choices.Pop();
                    }
                }
            }

            /// <summary>Chooses the next acceptable version of <paramref name="c"/>'s requirement and queues its dependencies; false when none is left.</summary>
            bool TryNext(Choice c, Dictionary<string, ModPackage> chosen, List<Requirement> items)
            {
                Requirement req = items[c.Position];
                while (c.Next < c.Versions.Count)
                {
                    ModPackage candidate = c.Versions[c.Next++];
                    if (!req.Range.Matches(candidate.Version))
                    {
                        continue;
                    }

                    c.AnyInRange = true;
                    if (!Acceptable(candidate, chosen, items, c.Position + 1, c.End, c.Depth))
                    {
                        continue;
                    }

                    Choose(chosen, candidate);
                    c.Current = candidate;
                    foreach (KeyValuePair<string, VersionRange> dep in candidate.Manifest.Dependencies.OrderBy(d => d.Key, StringComparer.Ordinal))
                    {
                        AddPending(items, new Requirement(dep.Key, dep.Value, candidate));
                    }

                    return true;
                }

                return false;
            }

            bool Acceptable(ModPackage candidate, Dictionary<string, ModPackage> chosen, List<Requirement> items, int from, int to, int depth)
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

                // The requirements still pending on this id, found through the index, not by a scan (#516).
                if (m_Positions.TryGetValue(candidate.Id, out List<int> positions))
                {
                    foreach (int i in positions)
                    {
                        if (i < from || i >= to) continue;
                        Requirement r = items[i];
                        if (!r.Range.Matches(candidate.Version))
                        {
                            Fail(depth, $"{r.Who} {r.Id} {r.Range}, which {candidate} is not.");
                            return false;
                        }
                    }
                }

                foreach (KeyValuePair<string, VersionRange> conflict in m.Conflicts)
                {
                    if (chosen.TryGetValue(conflict.Key, out ModPackage other) && conflict.Value.Matches(other.Version))
                    {
                        Fail(depth, $"{candidate} conflicts with {other}.");
                        return false;
                    }
                }

                if (m_ConflictedBy.TryGetValue(m.Id, out List<ModPackage> against))
                {
                    foreach (ModPackage other in against)
                    {
                        if (other.Manifest.Conflicts[m.Id].Matches(candidate.Version))
                        {
                            Fail(depth, $"{other} conflicts with {candidate}.");
                            return false;
                        }
                    }
                }

                if (m_NeededBy.TryGetValue(m.Id, out List<ModPackage> needing))
                {
                    foreach (ModPackage other in needing)
                    {
                        VersionRange range = other.Manifest.Dependencies[m.Id];
                        if (!range.Matches(candidate.Version))
                        {
                            Fail(depth, $"{other} needs {m.Id} {range}, which {candidate} is not.");
                            return false;
                        }
                    }
                }

                return true;
            }

            // Indexes over the search state, so a check costs what the package names, not what is chosen or pending.
            readonly Dictionary<string, List<int>> m_Positions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            readonly Dictionary<string, List<ModPackage>> m_ConflictedBy = new Dictionary<string, List<ModPackage>>(StringComparer.Ordinal);
            readonly Dictionary<string, List<ModPackage>> m_NeededBy = new Dictionary<string, List<ModPackage>>(StringComparer.Ordinal);

            void AddPending(List<Requirement> items, Requirement r)
            {
                if (!m_Positions.TryGetValue(r.Id, out List<int> list)) m_Positions[r.Id] = list = new List<int>();
                list.Add(items.Count);
                items.Add(r);
            }

            /// <summary>Cuts the pending list back to <paramref name="count"/>; positions are added in order, so each id's last ones go.</summary>
            void TruncatePending(List<Requirement> items, int count)
            {
                for (int i = items.Count - 1; i >= count; i--)
                {
                    List<int> list = m_Positions[items[i].Id];
                    list.RemoveAt(list.Count - 1);
                }

                items.RemoveRange(count, items.Count - count);
            }

            void Choose(Dictionary<string, ModPackage> chosen, ModPackage p)
            {
                chosen[p.Id] = p;
                foreach (string id in p.Manifest.Conflicts.Keys) Index(m_ConflictedBy, id).Add(p);
                foreach (string id in p.Manifest.Dependencies.Keys) Index(m_NeededBy, id).Add(p);
            }

            void Unchoose(Dictionary<string, ModPackage> chosen, ModPackage p)
            {
                chosen.Remove(p.Id);
                foreach (string id in p.Manifest.Conflicts.Keys) RemoveLast(m_ConflictedBy[id], p);
                foreach (string id in p.Manifest.Dependencies.Keys) RemoveLast(m_NeededBy[id], p);
            }

            static List<ModPackage> Index(Dictionary<string, List<ModPackage>> index, string id)
            {
                if (!index.TryGetValue(id, out List<ModPackage> list)) index[id] = list = new List<ModPackage>();
                return list;
            }

            static void RemoveLast(List<ModPackage> list, ModPackage p)
            {
                int i = list.LastIndexOf(p);
                if (i >= 0) list.RemoveAt(i);
            }
        }

        /// <summary>
        /// Dependencies first. Among packages free to go next, the game's own
        /// (core.*) go first, then by id, so the order never depends on the file
        /// system.
        /// </summary>
        static List<ModPackage> TopologicalOrder(Dictionary<string, ModPackage> chosen, Dictionary<string, int> preferred)
        {
            int Rank(ModPackage p) => preferred.TryGetValue(p.Id, out int r) ? r : 0;
            // Kahn's algorithm with a sorted set of the packages free to go next:
            // n log n, so a long chain of dependencies stays quick (#516).
            var order = new List<ModPackage>();
            var waiting = new Dictionary<string, int>(StringComparer.Ordinal);
            var dependants = new Dictionary<string, List<ModPackage>>(StringComparer.Ordinal);
            var ready = new SortedSet<ModPackage>(Comparer<ModPackage>.Create((a, b) =>
            {
                int core = (a.Manifest.IsCore ? 0 : 1).CompareTo(b.Manifest.IsCore ? 0 : 1);
                if (core != 0) return core;
                int rank = Rank(a).CompareTo(Rank(b));
                return rank != 0 ? rank : string.CompareOrdinal(a.Id, b.Id);
            }));
            foreach (ModPackage p in chosen.Values)
            {
                int count = 0;
                foreach (string dep in p.Manifest.Dependencies.Keys)
                {
                    count++;
                    if (!dependants.TryGetValue(dep, out List<ModPackage> list)) dependants[dep] = list = new List<ModPackage>();
                    list.Add(p);
                }

                waiting[p.Id] = count;
                if (count == 0) ready.Add(p);
            }

            while (ready.Count > 0)
            {
                ModPackage next = ready.Min;
                ready.Remove(next);
                order.Add(next);
                if (!dependants.TryGetValue(next.Id, out List<ModPackage> list)) continue;
                foreach (ModPackage d in list)
                {
                    if (--waiting[d.Id] == 0) ready.Add(d);
                }
            }

            if (order.Count < chosen.Count)
            {
                var placed = new HashSet<string>(order.Select(p => p.Id), StringComparer.Ordinal);
                throw new ModException("Dependency cycle between " + string.Join(", ", chosen.Values.Where(p => !placed.Contains(p.Id)).Select(p => p.Id)));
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
        public IEnumerable<ModRequest> ToRequests() => Entries.Select((e, i) => ModRequest.Exactly(e.Id, e.Version, i + 1));

        /// <summary>Recorded packages not installed at their exact version, in words for the player.</summary>
        public List<string> Missing(IEnumerable<ModPackage> available)
        {
            var have = new HashSet<(string, SemVersion)>(available.Select(p => (p.Id, p.Version)));
            return Entries.Where(e => !have.Contains((e.Id, e.Version))).Select(e => $"{e.Id} {e.Version}").ToList();
        }
    }
}
