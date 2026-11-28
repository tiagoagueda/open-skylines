using System;
using System.Collections.Generic;
using System.Linq;
using OpenSkylines.Core.Net;

namespace OpenSkylines.Core.Multiplayer
{
    /// <summary>A desync worked out: who differs at which turn, and in which sections.</summary>
    public sealed class DesyncFinding
    {
        public DesyncVerdict Verdict;
        public long Turn => Verdict.Turn;
        public int Coordinator;
        public int LocalPlayer;

        /// <summary>Diverged players not reported before (the ones this finding is about), ascending.</summary>
        public readonly List<int> NewlyDiverged = new List<int>();

        /// <summary>Every machine's section hashes heard for the turn, by player.</summary>
        public readonly SortedDictionary<int, IReadOnlyList<NetSectionHash>> Sections = new SortedDictionary<int, IReadOnlyList<NetSectionHash>>();

        /// <summary>The reference player whose sections the others were compared with; -1000 when none came.</summary>
        public int SectionReference = NoSections;

        /// <summary>For each newly diverged player, the sections that differ from the reference; missing when their sections never came.</summary>
        public readonly SortedDictionary<int, List<string>> DifferingByPlayer = new SortedDictionary<int, List<string>>();

        /// <summary>Players among the newly diverged who went out of sync too often (<see cref="DesyncStrikes"/>), ascending.</summary>
        public readonly List<int> Broken = new List<int>();

        /// <summary>How many times each newly diverged player went out of sync within the strike window.</summary>
        public readonly SortedDictionary<int, int> StrikeCounts = new SortedDictionary<int, int>();

        public const int NoSections = -1000;

        public bool LocalDiverged => NewlyDiverged.Contains(LocalPlayer);

        /// <summary>Every section that differs for anyone, in id order.</summary>
        public List<string> AllDiffering()
        {
            var all = new SortedSet<string>(StringComparer.Ordinal);
            foreach (List<string> l in DifferingByPlayer.Values)
            {
                all.UnionWith(l);
            }

            return all.ToList();
        }
    }

    /// <summary>
    /// Collects everyone's hashes per hash turn and works desyncs out (#372),
    /// with no Unity in it, so it is tested in .NET. Feed it this machine's
    /// hashes (<see cref="OwnHash"/>), the others' (<see cref="PeerHash"/>,
    /// <see cref="PeerSections"/>), and call <see cref="Update"/> after each.
    ///
    /// <para>A turn is judged once everyone playing has reported it, or
    /// <see cref="DecideAfterMs"/> after the first hash. When it is out of
    /// sync, this machine shares its section hashes for the turn
    /// (<see cref="ShareSections"/>, once) and waits for the diverged players'
    /// and a reference player's, up to <see cref="SectionsWaitMs"/>; then
    /// <see cref="Found"/>. A player is reported once until a later turn finds
    /// them back in sync (after their reload). Bounded:
    /// <see cref="KeptTurns"/> turns, those nearest this machine's own
    /// latest hash turn (the newest before it has one), and
    /// <see cref="NetLimits.MaxPlayers"/> + 2 hashes a turn.</para>
    /// </summary>
    public sealed class DesyncTracker
    {
        public const int KeptTurns = 64;

        sealed class TurnState
        {
            public readonly long Turn;
            public readonly Dictionary<int, ulong> Hashes = new Dictionary<int, ulong>();
            public readonly Dictionary<int, IReadOnlyList<NetSectionHash>> Sections = new Dictionary<int, IReadOnlyList<NetSectionHash>>();
            public long FirstMs;
            public bool HaveOwn;
            public bool Dirty = true;
            public bool Shared;
            public DesyncVerdict Waiting;
            public long WaitingSinceMs;
            public List<int> WaitingNew;

            public TurnState(long turn) => Turn = turn;
        }

        readonly SortedDictionary<long, TurnState> m_Turns = new SortedDictionary<long, TurnState>();
        readonly HashSet<int> m_Reported = new HashSet<int>();
        readonly Func<long> m_Clock;
        readonly DesyncStrikes m_Strikes;
        long m_OwnLatest;
        bool m_HaveOwn;

        public DesyncTracker(Func<long> clock, DesyncStrikes strikes = null)
        {
            m_Clock = clock ?? throw new ArgumentNullException(nameof(clock));
            m_Strikes = strikes ?? new DesyncStrikes();
        }

        public int LocalPlayer = LockstepSession.NoPlayer;
        public int Coordinator = LockstepSession.NoPlayer;

        /// <summary>A star game: the server's hash is the reference.</summary>
        public bool CoordinatorDecides;

        /// <summary>Who plays now (their hashes are awaited), the local machine included. Null: decide on the timeout alone.</summary>
        public Func<IEnumerable<int>> Members;

        public long DecideAfterMs = 5000;
        public long SectionsWaitMs = 5000;

        public DesyncStrikes Strikes => m_Strikes;

        /// <summary>Players reported diverged and not yet seen back in sync.</summary>
        public IReadOnlyCollection<int> Reported => m_Reported;

        /// <summary>Send this machine's section hashes for the turn to everyone.</summary>
        public event Action<long, IReadOnlyList<NetSectionHash>> ShareSections;

        public event Action<DesyncFinding> Found;

        public void OwnHash(SectionHashSet set)
        {
            if (set == null)
            {
                return;
            }

            if (!m_HaveOwn || set.Turn > m_OwnLatest)
            {
                m_OwnLatest = set.Turn;
                m_HaveOwn = true;
            }

            TurnState t = Get(set.Turn);
            if (t == null)
            {
                return;
            }

            t.Hashes[LocalPlayer] = set.Combined;
            t.Sections[LocalPlayer] = set.Sections;
            t.HaveOwn = true;
            t.Dirty = true;
        }

        public void PeerHash(int player, long turn, ulong hash)
        {
            if (player == LocalPlayer)
            {
                return;
            }

            TurnState t = Get(turn);
            if (t == null || (t.Hashes.Count >= NetLimits.MaxPlayers + 2 && !t.Hashes.ContainsKey(player)))
            {
                return;
            }

            if (!t.Hashes.TryGetValue(player, out ulong old) || old != hash)
            {
                t.Hashes[player] = hash;
                t.Dirty = true;
            }
        }

        public void PeerSections(int player, long turn, IReadOnlyList<NetSectionHash> sections)
        {
            if (player == LocalPlayer || sections == null)
            {
                return;
            }

            TurnState t = Get(turn);
            if (t == null || (t.Sections.Count >= NetLimits.MaxPlayers + 2 && !t.Sections.ContainsKey(player)))
            {
                return;
            }

            t.Sections[player] = sections.Take(SectionHashesMessage.MaxSections).ToList();
        }

        /// <summary>Judges what can be judged; raises <see cref="ShareSections"/> and <see cref="Found"/>.</summary>
        public void Update()
        {
            long now = m_Clock();
            HashSet<int> members = Members == null ? null : new HashSet<int>(Members());
            foreach (TurnState t in m_Turns.Values.ToList())
            {
                if (t.Waiting != null)
                {
                    if (SectionsComplete(t) || now - t.WaitingSinceMs >= SectionsWaitMs)
                    {
                        Report(t, now);
                    }

                    continue;
                }

                if (!t.HaveOwn || !t.Dirty)
                {
                    continue;
                }

                bool complete = members != null && members.All(p => t.Hashes.ContainsKey(p));
                if (!complete && now - t.FirstMs < DecideAfterMs)
                {
                    continue;
                }

                t.Dirty = false;
                DesyncVerdict v = DesyncJudge.Judge(t.Turn, t.Hashes, Coordinator, CoordinatorDecides);
                foreach (int p in v.ReferencePlayers)
                {
                    m_Reported.Remove(p); // back in sync (reloaded)
                }

                if (v.InSync)
                {
                    continue;
                }

                List<int> fresh = v.Diverged.Where(p => !m_Reported.Contains(p)).ToList();
                if (fresh.Count == 0)
                {
                    continue;
                }

                t.Waiting = v;
                t.WaitingNew = fresh;
                t.WaitingSinceMs = now;
                if (!t.Shared && t.Sections.TryGetValue(LocalPlayer, out IReadOnlyList<NetSectionHash> mine))
                {
                    t.Shared = true;
                    ShareSections?.Invoke(t.Turn, mine);
                }

                if (SectionsComplete(t))
                {
                    Report(t, now);
                }
            }
        }

        bool SectionsComplete(TurnState t) =>
            t.WaitingNew.All(p => t.Sections.ContainsKey(p)) && t.Waiting.ReferencePlayers.Any(p => t.Sections.ContainsKey(p));

        void Report(TurnState t, long now)
        {
            DesyncVerdict v = t.Waiting;
            var f = new DesyncFinding { Verdict = v, Coordinator = Coordinator, LocalPlayer = LocalPlayer };
            f.NewlyDiverged.AddRange(t.WaitingNew);
            foreach (KeyValuePair<int, IReadOnlyList<NetSectionHash>> kv in t.Sections)
            {
                f.Sections[kv.Key] = kv.Value;
            }

            // The reference machine to compare with: the coordinator, else this one, else the lowest.
            IEnumerable<int> candidates = v.ReferencePlayers.OrderBy(p => p == Coordinator ? 0 : p == LocalPlayer ? 1 : 2).ThenBy(p => p);
            foreach (int p in candidates)
            {
                if (t.Sections.ContainsKey(p))
                {
                    f.SectionReference = p;
                    break;
                }
            }

            foreach (int p in f.NewlyDiverged)
            {
                if (f.SectionReference != DesyncFinding.NoSections && t.Sections.TryGetValue(p, out IReadOnlyList<NetSectionHash> theirs))
                {
                    f.DifferingByPlayer[p] = DesyncJudge.DifferingSections(t.Sections[f.SectionReference], theirs);
                }

                m_Reported.Add(p);
                int strikes = m_Strikes.Record(p, now);
                f.StrikeCounts[p] = strikes;
                if (strikes >= m_Strikes.Limit)
                {
                    f.Broken.Add(p);
                }
            }

            t.Waiting = null;
            t.WaitingNew = null;
            Found?.Invoke(f);
        }

        TurnState Get(long turn)
        {
            if (m_Turns.TryGetValue(turn, out TurnState t))
            {
                return t;
            }

            if (m_Turns.Count >= KeptTurns)
            {
                if (m_HaveOwn)
                {
                    // Full: let go of the turn farthest from this machine's own
                    // (the oldest on a tie), so hashes a peer sends for far
                    // turns cannot push out the ones being judged (#497).
                    TurnState worst = null;
                    long worstDistance = -1;
                    foreach (TurnState k in m_Turns.Values)
                    {
                        long d = Distance(k.Turn, m_OwnLatest);
                        if (d > worstDistance)
                        {
                            worst = k;
                            worstDistance = d;
                        }
                    }

                    if (Distance(turn, m_OwnLatest) >= worstDistance)
                    {
                        return null;
                    }

                    m_Turns.Remove(worst.Turn);
                }
                else
                {
                    long oldest = m_Turns.Keys.First();
                    if (turn < oldest)
                    {
                        return null;
                    }

                    m_Turns.Remove(oldest);
                }
            }

            t = new TurnState(turn) { FirstMs = m_Clock() };
            m_Turns[turn] = t;
            return t;
        }

        static long Distance(long a, long b)
        {
            long d = a - b;
            return d == long.MinValue ? long.MaxValue : Math.Abs(d);
        }
    }
}
