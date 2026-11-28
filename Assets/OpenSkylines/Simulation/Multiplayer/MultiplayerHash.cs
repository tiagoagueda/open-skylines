using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Saving;
using Unity.Entities;

namespace OpenSkylines.Simulation.Multiplayer
{
    /// <summary>
    /// The state hash a multiplayer session compares (#372, docs/MULTIPLAYER.md
    /// "Desync detection"). The runtime calls <see cref="Compute"/> at each of
    /// the session's hash turns, after the last tick of that turn and before
    /// the next one runs, and reports what it returns with
    /// <c>LockstepSession.ReportHash</c>.
    ///
    /// <para>A full <see cref="WorldSaver.StateHash"/> costs as much as a save
    /// (tens to hundreds of milliseconds in a mid-size city), so each hash
    /// round covers a rotating window of sections (<see cref="DesyncHashPlan"/>):
    /// the clock and every n-th other section, all of them once a cycle. Each
    /// section is captured as a save writes it and hashed with
    /// <see cref="StateDigest"/>; the round's hash combines them, and the
    /// per-section hashes are kept for the desync report
    /// (<see cref="MultiplayerDesync"/>).</para>
    ///
    /// <para>Like a save, capturing gives persistent ids to owned entities
    /// that have none yet. Every machine does it for the same sections at the
    /// same turn, so they stay alike.</para>
    /// </summary>
    public static class MultiplayerHash
    {
        public const int KeptRounds = 16;

        static readonly List<SectionHashSet> s_Recent = new List<SectionHashSet>();

        /// <summary>Sections per hash round besides the clock; 0 or less hashes everything every round. Every machine must use the same value.</summary>
        public static int SectionsPerRound = DesyncHashPlan.DefaultSectionsPerRound;

        /// <summary>The last round's cost on this machine, in milliseconds.</summary>
        public static double LastCostMs { get; private set; }

        /// <summary>The worst round's cost since the session started (<see cref="ResetCost"/>).</summary>
        public static double WorstCostMs { get; private set; }

        /// <summary>Raised with each round's hashes, after <see cref="Compute"/>.</summary>
        public static event Action<SectionHashSet> Computed;

        /// <summary>
        /// This machine's hash for hash turn <paramref name="turn"/>: the
        /// combination of the hashes of the sections in that turn's window.
        /// </summary>
        public static ulong Compute(EntityManager em, long turn, int hashEveryTurns, IReadOnlyList<SaveSection> sections = null)
        {
            var watch = Stopwatch.StartNew();
            SectionHashSet set = Sections(em, turn, DesyncHashPlan.RoundOf(turn, hashEveryTurns), SectionsPerRound, sections);
            LastCostMs = watch.Elapsed.TotalMilliseconds;
            WorstCostMs = Math.Max(WorstCostMs, LastCostMs);
            s_Recent.Add(set);
            if (s_Recent.Count > KeptRounds)
            {
                s_Recent.RemoveAt(0);
            }

            Computed?.Invoke(set);
            return set.Combined;
        }

        /// <summary>The section hashes of one round's window (<paramref name="perRound"/> 0 or less: every section).</summary>
        public static SectionHashSet Sections(EntityManager em, long turn, long round, int perRound, IReadOnlyList<SaveSection> sections = null)
        {
            sections = sections ?? SaveRegistry.Sections;
            var window = new HashSet<string>(DesyncHashPlan.Window(sections.Select(s => s.Id), round, perRound), StringComparer.Ordinal);
            List<SaveSection> chosen = sections.Where(s => window.Contains(s.Id)).ToList();
            var file = new SaveFile { Chunks = WorldSaver.Capture(em, chosen, new List<string>()) };

            // Machines keep the map in different folders; core.map names it.
            SaveSnapshot.MakeMapFolderPortable(file, MultiplayerSnapshots.ContentRoots());
            return new SectionHashSet(turn, file.Chunks.Select(c => new NetSectionHash(c.Id, SectionHashSet.HashSection(c.Id, c.Version, c.Data))));
        }

        /// <summary>Every section's hash at once (what <see cref="WorldSaver.StateHash"/> covers, without this machine's own sections), for tools and tests.</summary>
        public static SectionHashSet Full(EntityManager em, long turn = 0, IReadOnlyList<SaveSection> sections = null) => Sections(em, turn, 0, 0, sections);

        /// <summary>This machine's hashes for a recent hash turn, or null.</summary>
        public static SectionHashSet Recent(long turn) => s_Recent.LastOrDefault(s => s.Turn == turn);

        public static void ResetCost()
        {
            LastCostMs = 0;
            WorstCostMs = 0;
            s_Recent.Clear();
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            ResetCost();
            SectionsPerRound = DesyncHashPlan.DefaultSectionsPerRound;
            Computed = null;
        }
    }
}
