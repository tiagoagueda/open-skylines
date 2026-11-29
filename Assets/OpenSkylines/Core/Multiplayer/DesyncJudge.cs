using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>
    /// Which save sections the multiplayer state hash covers at each hash turn
    /// (#372, docs/MULTIPLAYER.md "Desync detection"). Capturing every section
    /// costs as much as a save, too much for every second, so each hash round
    /// covers a rotating window: the clock always, and every
    /// <c>cycle</c>-th of the other sections in id order, so the whole state
    /// is covered once every cycle of rounds. Every machine picks the same
    /// window for the same turn. Sections that are one machine's own and not
    /// the simulation (the timeline, which is translated and routed per
    /// player; camera bookmarks and paths) are never hashed.
    /// </summary>
    public static class DesyncHashPlan
    {
        /// <summary>Sections per round besides the clock. Fewer: cheaper rounds, longer to cover everything.</summary>
        public const int DefaultSectionsPerRound = 8;

        /// <summary>Hashed every round: cheap, and a diverged clock or seed breaks everything else.</summary>
        public static readonly string[] Always = { "core.clock" };

        /// <summary>
        /// One machine's own state, never compared. A mod section that holds
        /// such state (a UI layout) adds its id here.
        /// </summary>
        public static readonly HashSet<string> LocalOnly = new HashSet<string>(StringComparer.Ordinal)
        {
            "core.notifications",
            "advisors.board",
            "camera.bookmarks",
            "camera.cinematic",
            "statistics.networks", // traffic and utility history: each machine's traffic totals restart when it loads (issue #590)
            "statistics.chronicle", // the events marked on charts and the year in review: of this machine's municipality (#672, #655)
            "statistics.session", // where this machine's last session of play began, for the summary on loading (#804)
        };

        /// <summary>The hash round of a hash turn (the session's hash turns are those where (turn + 1) is a multiple of the interval).</summary>
        public static long RoundOf(long turn, int hashEveryTurns) => (turn + 1) / Math.Max(1, hashEveryTurns);

        /// <summary>Rounds to cover every section once.</summary>
        public static int Cycle(int rotatingSections, int perRound)
        {
            perRound = Math.Max(1, perRound);
            return Math.Max(1, (rotatingSections + perRound - 1) / perRound);
        }

        /// <summary>The sections a round hashes, in id order (ordinal). <paramref name="perRound"/> 0 or less: all of them.</summary>
        public static List<string> Window(IEnumerable<string> sectionIds, long round, int perRound = DefaultSectionsPerRound)
        {
            List<string> ids = sectionIds.Where(id => id != null && !LocalOnly.Contains(id)).Distinct().ToList();
            ids.Sort(StringComparer.Ordinal);
            if (perRound <= 0)
            {
                return ids;
            }

            var always = new List<string>();
            var rotating = new List<string>();
            foreach (string id in ids)
            {
                (Array.IndexOf(Always, id) >= 0 ? always : rotating).Add(id);
            }

            int cycle = Cycle(rotating.Count, perRound);
            long slot = ((round % cycle) + cycle) % cycle;
            var result = new List<string>(always);
            for (int i = 0; i < rotating.Count; i++)
            {
                if (i % cycle == slot)
                {
                    result.Add(rotating[i]);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }

    /// <summary>One machine's per-section hashes for one hash turn, and the hash it reports (their combination).</summary>
    public sealed class SectionHashSet
    {
        public long Turn { get; }

        /// <summary>By id, ordinal order.</summary>
        public IReadOnlyList<NetSectionHash> Sections { get; }

        /// <summary>What the session reports for the turn.</summary>
        public ulong Combined { get; }

        public SectionHashSet(long turn, IEnumerable<NetSectionHash> sections)
        {
            Turn = turn;
            var list = (sections ?? Array.Empty<NetSectionHash>()).ToList();
            list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            Sections = list;
            ulong h = StateDigest.Add(StateDigest.Seed, (ulong)list.Count);
            foreach (NetSectionHash s in list)
            {
                h = StateDigest.Add(StateDigest.Add(h, s.Id), s.Hash);
            }

            Combined = StateDigest.Finish(h);
        }

        /// <summary>The hash of one section's saved bytes, with its id and layout version.</summary>
        public static ulong HashSection(string id, int version, byte[] data)
        {
            ulong h = StateDigest.Add(StateDigest.Seed, id);
            h = StateDigest.Add(h, (ulong)(uint)version);
            return StateDigest.Finish(StateDigest.Add(h, data));
        }

        public bool TryGet(string id, out ulong hash)
        {
            foreach (NetSectionHash s in Sections)
            {
                if (s.Id == id)
                {
                    hash = s.Hash;
                    return true;
                }
            }

            hash = 0;
            return false;
        }
    }

    /// <summary>The outcome of comparing everyone's hash for one turn.</summary>
    public sealed class DesyncVerdict
    {
        public long Turn;

        /// <summary>The hash taken as right.</summary>
        public ulong Reference;

        /// <summary>The players who have it, ascending.</summary>
        public readonly List<int> ReferencePlayers = new List<int>();

        /// <summary>The players who have another hash, ascending: they reload the coordinator's game.</summary>
        public readonly List<int> Diverged = new List<int>();

        /// <summary>Every hash heard, by player.</summary>
        public readonly SortedDictionary<int, ulong> Hashes = new SortedDictionary<int, ulong>();

        public bool InSync => Diverged.Count == 0;
    }

    /// <summary>
    /// Who is right when hashes differ, the same on every machine that heard
    /// the same hashes (#372). A star game: the server, always. A mesh: the
    /// largest group of equal hashes; a tie goes to the group with the
    /// coordinator (so in a two-player game the coordinator wins), and
    /// failing that to the group with the lowest player number.
    /// </summary>
    public static class DesyncJudge
    {
        public static DesyncVerdict Judge(long turn, IReadOnlyDictionary<int, ulong> hashes, int coordinator, bool coordinatorDecides)
        {
            var v = new DesyncVerdict { Turn = turn };
            if (hashes == null || hashes.Count == 0)
            {
                return v;
            }

            foreach (KeyValuePair<int, ulong> kv in hashes)
            {
                v.Hashes[kv.Key] = kv.Value;
            }

            if (coordinatorDecides && hashes.TryGetValue(coordinator, out ulong server))
            {
                v.Reference = server;
            }
            else
            {
                var groups = v.Hashes.GroupBy(kv => kv.Value)
                    .Select(g => (hash: g.Key, count: g.Count(), coordinator: g.Any(kv => kv.Key == coordinator), lowest: g.Min(kv => kv.Key)))
                    .OrderByDescending(g => g.count)
                    .ThenByDescending(g => g.coordinator)
                    .ThenBy(g => g.lowest)
                    .ToList();
                v.Reference = groups[0].hash;
            }

            foreach (KeyValuePair<int, ulong> kv in v.Hashes)
            {
                (kv.Value == v.Reference ? v.ReferencePlayers : v.Diverged).Add(kv.Key);
            }

            return v;
        }

        /// <summary>
        /// The sections whose hashes differ between two machines' sets for the
        /// same turn, in id order; a section only one of them hashed counts as
        /// differing (the two run different sections: other mods).
        /// </summary>
        public static List<string> DifferingSections(IReadOnlyList<NetSectionHash> reference, IReadOnlyList<NetSectionHash> other)
        {
            var a = new Dictionary<string, ulong>(StringComparer.Ordinal);
            foreach (NetSectionHash s in reference ?? Array.Empty<NetSectionHash>())
            {
                a[s.Id] = s.Hash;
            }

            var b = new Dictionary<string, ulong>(StringComparer.Ordinal);
            foreach (NetSectionHash s in other ?? Array.Empty<NetSectionHash>())
            {
                b[s.Id] = s.Hash;
            }

            var result = new List<string>();
            foreach (string id in a.Keys.Union(b.Keys))
            {
                if (!a.TryGetValue(id, out ulong x) || !b.TryGetValue(id, out ulong y) || x != y)
                {
                    result.Add(id);
                }
            }

            result.Sort(StringComparer.Ordinal);
            return result;
        }
    }

    /// <summary>
    /// How often each player went out of sync lately: a machine that does it
    /// <see cref="Limit"/> times within <see cref="WindowMs"/> is taken for one
    /// whose simulation is not deterministic (a different CPU's maths, a
    /// broken install), and stops being reloaded.
    /// </summary>
    public sealed class DesyncStrikes
    {
        public const int DefaultLimit = 3;
        public const long DefaultWindowMs = 10 * 60 * 1000;

        readonly Dictionary<int, List<long>> m_Times = new Dictionary<int, List<long>>();

        public int Limit = DefaultLimit;
        public long WindowMs = DefaultWindowMs;

        /// <summary>Counts a desync of <paramref name="player"/> at <paramref name="nowMs"/>; returns how many fall within the window.</summary>
        public int Record(int player, long nowMs)
        {
            if (!m_Times.TryGetValue(player, out List<long> times))
            {
                times = new List<long>();
                m_Times[player] = times;
            }

            times.Add(nowMs);
            return Count(player, nowMs);
        }

        public int Count(int player, long nowMs)
        {
            if (!m_Times.TryGetValue(player, out List<long> times))
            {
                return 0;
            }

            times.RemoveAll(t => t <= nowMs - WindowMs);
            return times.Count;
        }

        public bool IsBroken(int player, long nowMs) => Count(player, nowMs) >= Limit;

        public void Clear() => m_Times.Clear();
    }
}
