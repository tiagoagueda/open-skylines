using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using Unity.Entities;
using Debug = UnityEngine.Debug;

namespace OpenSkylines.Simulation.Multiplayer
{
    /// <summary>
    /// Desync detection for a running session (#372, docs/MULTIPLAYER.md
    /// "Desync detection"): collects everyone's hashes (this machine's from
    /// <see cref="MultiplayerHash"/>), asks for and compares section hashes
    /// when they differ, tells the players, writes the report file, and
    /// reloads this machine from the coordinator when it is the one that
    /// diverged.
    ///
    /// <para>The runtime's part: <see cref="Attach"/> once the session has its
    /// player number (and again after a rejoin), <see cref="Detach"/> when it
    /// ends; <see cref="MultiplayerHash.Compute"/> at each hash turn; set
    /// <see cref="Resync"/> (leave, then join again as a returning player:
    /// the coordinator's snapshot is loaded by the join code) and
    /// <see cref="RecentCommands"/>.</para>
    /// </summary>
    public sealed class MultiplayerDesync : IDisposable
    {
        /// <summary>How many turns of commands the report lists.</summary>
        public const int CommandTurns = 50;

        /// <summary>Reports kept in the folder; older ones are deleted.</summary>
        public const int KeptReports = 30;

        static readonly Stopwatch s_Clock = Stopwatch.StartNew();
        static DesyncStrikes s_Strikes = new DesyncStrikes();

        /// <summary>The attached session's, or null.</summary>
        public static MultiplayerDesync Current { get; private set; }

        /// <summary>
        /// Setting: also save this machine's whole state as it diverged, next
        /// to the report (<c>.ossave</c>), on the machines that reload. Off by
        /// default (a save of a large city is big and slow).
        /// </summary>
        public static bool SaveLocalState;

        /// <summary>
        /// Set by the runtime: leave the session and join it again as the
        /// same player (the rejoin token), so this machine loads the
        /// coordinator's snapshot and catches up. Called from inside the
        /// session's Poll: defer the work to after it. False: it cannot.
        /// </summary>
        public static Func<string, bool> Resync;

        /// <summary>Set by the runtime: the commands applied from a tick on, oldest first, as type names only.</summary>
        public static Func<ulong, IReadOnlyList<DesyncCommandEntry>> RecentCommands;

        /// <summary>Raised after each desync is reported: the finding and the report file (null when it could not be written).</summary>
        public static event Action<DesyncFinding, string> Reported;

        /// <summary>The report folder: <c>&lt;persistent data&gt;/Desyncs</c>.</summary>
        public static string Folder => Path.Combine(UnityEngine.Application.persistentDataPath, DesyncReport.Folder);

        readonly LockstepSession m_Session;
        readonly LocalIdentity m_Identity;
        readonly DesyncTracker m_Tracker;

        MultiplayerDesync(LockstepSession session, LocalIdentity identity)
        {
            m_Session = session;
            m_Identity = identity;
            m_Tracker = new DesyncTracker(() => s_Clock.ElapsedMilliseconds, s_Strikes) { Members = Members };
            m_Tracker.ShareSections += (turn, sections) => m_Session.ReportSectionHashes(turn, sections);
            m_Tracker.Found += OnFound;
            m_Session.HashReceived += OnHash;
            m_Session.SectionHashesReceived += OnSections;
            MultiplayerHash.Computed += OnComputed;
        }

        /// <summary>Watches <paramref name="session"/> (replacing any other). <paramref name="identity"/> gives the game version and mod-set digest for the report.</summary>
        public static MultiplayerDesync Attach(LockstepSession session, LocalIdentity identity = null)
        {
            if (session == null)
            {
                throw new ArgumentNullException(nameof(session));
            }

            Detach();
            MultiplayerHash.ResetCost();
            Current = new MultiplayerDesync(session, identity);
            return Current;
        }

        public static void Detach()
        {
            Current?.Dispose();
            Current = null;
        }

        public void Dispose()
        {
            m_Session.HashReceived -= OnHash;
            m_Session.SectionHashesReceived -= OnSections;
            MultiplayerHash.Computed -= OnComputed;
            if (Current == this)
            {
                Current = null;
            }
        }

        public DesyncTracker Tracker => m_Tracker;

        IEnumerable<int> Members()
        {
            var set = new HashSet<int>(m_Session.Players.Where(p => p.Member).Select(p => p.Player));
            if (m_Session.LocalPlayer != LockstepSession.NoPlayer || m_Session.IsServer)
            {
                set.Add(m_Session.LocalPlayer);
            }

            if (m_Session.Kind == Core.Net.SessionKind.Star)
            {
                set.Add(m_Session.Coordinator);
            }

            return set;
        }

        void Sync()
        {
            m_Tracker.LocalPlayer = m_Session.LocalPlayer;
            m_Tracker.Coordinator = m_Session.Coordinator;
            m_Tracker.CoordinatorDecides = m_Session.Kind == Core.Net.SessionKind.Star;
        }

        void OnComputed(SectionHashSet set)
        {
            Sync();
            m_Tracker.OwnHash(set);
            m_Tracker.Update();
        }

        void OnHash(int player, long turn, ulong hash)
        {
            Sync();
            m_Tracker.PeerHash(player, turn, hash);
            m_Tracker.Update();
        }

        void OnSections(int player, long turn, IReadOnlyList<NetSectionHash> sections)
        {
            Sync();
            m_Tracker.PeerSections(player, turn, sections);
            m_Tracker.Update();
        }

        void OnFound(DesyncFinding f)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            bool haveWorld = world != null && world.IsCreated;
            ulong tick = m_Session.TickOfTurn(f.Turn + 1); // the hash is of the state after turn T
            var report = new DesyncReport
            {
                Finding = f,
                TimeUtc = DateTime.UtcNow,
                GameVersion = m_Identity?.GameVersion ?? "",
                Kind = m_Session.Kind,
                Tick = tick,
                HashCostMs = MultiplayerHash.LastCostMs,
                ModSetDigestBytes = m_Identity?.ModSetDigest,
                CommandTurns = CommandTurns,
            };
            foreach (NetPeerInfo p in m_Session.Players)
            {
                report.Names[p.Player] = p.Name;
            }

            ulong span = (ulong)CommandTurns * (ulong)m_Session.Settings.TicksPerTurn;
            try
            {
                IReadOnlyList<DesyncCommandEntry> commands = RecentCommands?.Invoke(tick > span ? tick - span : 0);
                if (commands != null)
                {
                    report.Commands.AddRange(commands.Take(4096));
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("Desync report: the command log could not be read: " + e.Message);
            }

            string path = null;
            try
            {
                Directory.CreateDirectory(Folder);
                string name = DesyncReport.FileName(report.TimeUtc, f.Turn);
                path = Path.Combine(Folder, name);
                if (SaveLocalState && f.LocalDiverged && haveWorld)
                {
                    // Only on a machine that reloads: capturing gives missing
                    // persistent ids, which on a machine that plays on would
                    // make it differ from the others.
                    string save = Path.ChangeExtension(path, SaveFile.Extension);
                    var file = new SaveFile { Chunks = WorldSaver.Capture(world.EntityManager, SaveRegistry.Sections, new List<string>()) };
                    file.Header.Tick = tick;
                    file.Header.GameVersion = report.GameVersion;
                    file.Header.Title = "Desync at turn " + f.Turn;
                    using (FileStream s = File.Create(save))
                    {
                        file.Write(s);
                    }

                    report.LocalSavePath = save;
                }

                File.WriteAllText(path, report.Format(), new System.Text.UTF8Encoding(false));
                Prune();
            }
            catch (Exception e)
            {
                Debug.LogWarning("The desync report could not be written: " + e.Message);
                path = null;
            }

            Notify(f, report, path, haveWorld ? CalendarMs(world.EntityManager) : 0);
            Debug.LogWarning($"Multiplayer desync at turn {f.Turn} (tick {tick}): {string.Join(", ", f.NewlyDiverged.Select(report.Label))} differ in {Sections(f)}. Report: {path ?? "not written"}");
            Reported?.Invoke(f, path);
            Recover(f, report);
        }

        static string Sections(DesyncFinding f)
        {
            if (f.DifferingByPlayer.Count == 0)
            {
                return Translations.T("unknown sections (their hashes did not come)");
            }

            List<string> all = f.AllDiffering();
            return all.Count == 0 ? Translations.T("none of the sections hashed this turn") : string.Join(", ", all);
        }

        static void Notify(DesyncFinding f, DesyncReport report, string path, long calendarMs)
        {
            string diverged = string.Join(", ", f.NewlyDiverged.Select(report.Label));
            string reference = string.Join(", ", f.Verdict.ReferencePlayers.Select(report.Label));
            NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Critical,
                Translations.T("The game went out of sync at turn {0}", f.Turn),
                Translations.T("{0} no longer matched {1}. Differing: {2}. Report: {3}", diverged, reference, Sections(f), path ?? Translations.T("not written")));

            long minutes = s_Strikes.WindowMs / 60000;
            foreach (int p in f.Broken)
            {
                if (p == f.LocalPlayer)
                {
                    continue;
                }

                NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Critical,
                    Translations.T("{0} keeps going out of sync", report.Label(p)),
                    Translations.T("{0} times in {1} minutes: the simulation is not deterministic on that machine.", f.StrikeCounts[p], minutes));
            }
        }

        void Recover(DesyncFinding f, DesyncReport report)
        {
            if (!f.LocalDiverged)
            {
                return;
            }

            long calendarMs = 0;
            World world = World.DefaultGameObjectInjectionWorld;
            if (world != null && world.IsCreated)
            {
                calendarMs = CalendarMs(world.EntityManager);
            }

            if (f.Broken.Contains(f.LocalPlayer))
            {
                long minutes = s_Strikes.WindowMs / 60000;
                string text = Translations.T("This machine went out of sync {0} times in {1} minutes: the simulation is not deterministic on it, so it leaves the game. The others play on; you can join again.", f.StrikeCounts[f.LocalPlayer], minutes);
                NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Critical, Translations.T("Determinism is broken on this machine"), text);
                Debug.LogError(text);
                m_Session.Leave(Translations.T("Determinism is broken on this machine"));
                return;
            }

            bool reloading = false;
            try
            {
                reloading = Resync != null && Resync(Translations.T("out of sync at turn {0}", f.Turn));
            }
            catch (Exception e)
            {
                Debug.LogError("Desync recovery failed: " + e);
            }

            NotificationFeed.Post(calendarMs, NotificationArea.General, Importance.Critical,
                Translations.T("This machine went out of sync"),
                reloading
                    ? Translations.T("It reloads the game from {0} and catches up.", report.Label(f.Coordinator))
                    : Translations.T("It cannot reload by itself: leave the game and join it again."));
        }

        static long CalendarMs(EntityManager em)
        {
            using EntityQuery q = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out SimClock c) ? c.CalendarMs : 0;
        }

        static void Prune()
        {
            var files = new DirectoryInfo(Folder).GetFiles("desync-*").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
            var reports = files.Where(f => f.Extension == ".txt").ToList();
            foreach (FileInfo old in reports.Skip(KeptReports))
            {
                old.Delete();
                string save = Path.ChangeExtension(old.FullName, SaveFile.Extension);
                if (File.Exists(save))
                {
                    File.Delete(save);
                }
            }
        }

        /// <summary>For tests: forget every player's past desyncs.</summary>
        public static void ResetStrikes() => s_Strikes = new DesyncStrikes();

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Current = null;
            s_Strikes = new DesyncStrikes();
            SaveLocalState = false;
            Resync = null;
            RecentCommands = null;
            Reported = null;
        }
    }
}
