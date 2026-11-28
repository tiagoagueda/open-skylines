using System;
using System.Collections.Generic;
using System.Diagnostics;
using OpenSkylines.Commands;
using OpenSkylines.Core;
using OpenSkylines.Core.Localization;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using OpenSkylines.Core.Traffic;
using OpenSkylines.Simulation;
using Unity.Entities;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The before and after comparison (issue #104, A/B Street's idea), run
    /// from the statistics window's "Before and after" tab:
    /// <list type="number">
    /// <item>The player marks the city: a snapshot (the save chunks) is kept in memory.</item>
    /// <item>The player changes the city and plays on. Every action applied
    /// after the mark is kept (<see cref="ReplayAction"/>).</item>
    /// <item>Compare: the city pauses, and the span from the mark (a game
    /// day by default) is replayed twice in a second world
    /// (<see cref="DayReplay"/>), first without the actions, then with them,
    /// a slice of ticks per frame. Their measures are compared
    /// (<see cref="BeforeAfter.Compare"/>).</item>
    /// <item>The replays share the game's static sessions, so the city is
    /// then put back from a save taken when the comparison started, the way
    /// loading a save opens a city (<see cref="GameFlow.ReopenCity"/>). The
    /// mark and the kept actions survive that; the comparison opens again.</item>
    /// </list>
    /// Nothing here is simulation state: the mark lives until the game
    /// quits, another city opens, or the player forgets it.
    /// </summary>
    public static class BeforeAfterSession
    {
        /// <summary>Time a frame may spend on the replays, in milliseconds.</summary>
        const double FrameBudgetMs = 40;

        const int TicksPerStep = 32;

        static IReadOnlyList<SaveChunk> s_Snapshot;
        static World s_World;
        static Dictionary<Entity, ulong> s_Ids;
        static int s_HistoryCursor;
        static readonly List<ReplayAction> s_Actions = new List<ReplayAction>();

        static SaveFile s_City;
        static bool s_CityUnsaved;
        static DayReplay s_Run;
        static bool s_WithChanges;
        static long s_Ticks;
        static DayMeasures s_Without;
        static bool s_Reopening;

        /// <summary>The finished comparison, kept until the next or until the mark is forgotten.</summary>
        public sealed class Result
        {
            public long MarkCalendarMs;
            public long Ticks;
            public int Actions;
            public int Skipped;
            public List<ComparisonRow> Rows;
        }

        public static bool HasMark => s_Snapshot != null;

        public static bool Running => s_Run != null;

        /// <summary>Calendar time of the mark.</summary>
        public static long MarkCalendarMs { get; private set; }

        /// <summary>Actions applied since the mark and kept for the replay.</summary>
        public static int ActionCount => s_Actions.Count;

        /// <summary>Actions since the mark that name something made after it, which a replay cannot find.</summary>
        public static int Unreplayable { get; private set; }

        public static Result Last { get; private set; }

        /// <summary>Set when the city reopens after a comparison, for the statistics window to show it.</summary>
        public static bool ShowOnOpen { get; set; }

        /// <summary>Which half runs now (false: without the changes), and how far it is, 0 to 1.</summary>
        public static bool RunningWithChanges => s_WithChanges;

        public static float Progress => s_Run?.Progress ?? 0f;

        /// <summary>
        /// Why the comparison cannot run now, or null (issue #545): in a
        /// multiplayer game the replay would share the simulation's state with
        /// the lockstep world, which keeps ticking (the city cannot pause for
        /// one player), and reopening the city afterwards leaves the session.
        /// </summary>
        public static string Unavailable => OpenSkylines.Commands.Multiplayer.MultiplayerRuntime.InSession
            ? Translations.T("Not in a multiplayer game: the city cannot stop for one player while the day is played again.")
            : null;

        /// <summary>Marks the city as it is now. Main thread, between ticks.</summary>
        public static bool Mark(List<string> errors)
        {
            if (Unavailable is string unavailable)
            {
                errors.Add(unavailable);
                return false;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (Running || world == null || !world.IsCreated || !MapSession.HasMap)
            {
                errors.Add(Translations.T("There is no city to mark."));
                return false;
            }

            try
            {
                var warnings = new List<string>();
                s_Snapshot = WorldSaver.Capture(world.EntityManager, SaveRegistry.Sections, warnings);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                errors.Add(e.Message);
                s_Snapshot = null;
                return false;
            }

            s_Reopening = false;
            s_World = world;
            s_Ids = ReplayAction.IdsOf(world.EntityManager);
            s_HistoryCursor = CommandQueue.History.Count;
            s_Actions.Clear();
            Unreplayable = 0;
            Last = null;
            using (EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>()))
            {
                MarkCalendarMs = q.TryGetSingleton(out SimClock clock) ? clock.CalendarMs : 0;
            }

            Driver.Ensure();
            return true;
        }

        /// <summary>Throws the mark and the last result away.</summary>
        public static void Forget()
        {
            Cancel();
            s_Snapshot = null;
            s_World = null;
            s_Ids = null;
            s_Actions.Clear();
            Unreplayable = 0;
            Last = null;
        }

        /// <summary>Starts comparing <paramref name="ticks"/> ticks from the mark. The city pauses.</summary>
        public static bool Start(long ticks, List<string> errors)
        {
            if (Unavailable is string unavailable)
            {
                errors.Add(unavailable);
                return false;
            }

            World world = World.DefaultGameObjectInjectionWorld;
            if (!HasMark || Running || world == null || !world.IsCreated)
            {
                errors.Add(Translations.T("Mark the city first."));
                return false;
            }

            Track();
            try
            {
                var warnings = new List<string>();
                s_CityUnsaved = SaveGames.HasUnsavedChanges;
                s_City = SaveGames.Capture(world.EntityManager, Translations.T("Before and after"), false, warnings);
                GameSpeed.Paused = true;
                s_Ticks = ticks;
                s_WithChanges = false;
                s_Without = null;
                s_Run = new DayReplay(s_Snapshot, null, ticks);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                errors.Add(e.Message);
                Stop(failed: e.Message);
                return false;
            }

            Driver.Ensure();
            return true;
        }

        /// <summary>Stops a comparison under way and puts the city back.</summary>
        public static void Cancel()
        {
            if (Running) Stop(failed: null);
        }

        /// <summary>Once a frame: runs the replays, or keeps the actions taken since the mark.</summary>
        static void Update()
        {
            if (s_Reopening)
            {
                // Waiting for the city to open again (if it could not, the next mark starts afresh).
                return;
            }

            if (HasMark && World.DefaultGameObjectInjectionWorld != s_World)
            {
                // Another city (or a new game) replaced the world the mark was taken in.
                Forget();
                return;
            }

            if (!Running)
            {
                Track();
                return;
            }

            GameSpeed.Paused = true;
            var watch = Stopwatch.StartNew();
            try
            {
                while (watch.Elapsed.TotalMilliseconds < FrameBudgetMs)
                {
                    if (!s_Run.Step(TicksPerStep)) continue;

                    DayMeasures measures = s_Run.Measures();
                    if (!s_WithChanges)
                    {
                        s_Without = measures;
                        s_Run.Dispose();
                        s_WithChanges = true;
                        s_Run = new DayReplay(s_Snapshot, s_Actions, s_Ticks);
                        continue;
                    }

                    Last = new Result
                    {
                        MarkCalendarMs = MarkCalendarMs,
                        Ticks = s_Ticks,
                        Actions = s_Run.Applied,
                        Skipped = s_Run.Skipped + Unreplayable,
                        Rows = BeforeAfter.Compare(s_Without, measures),
                    };
                    Stop(failed: null);
                    return;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Stop(failed: e.Message);
            }
        }

        /// <summary>Keeps the actions applied since the last look.</summary>
        static void Track()
        {
            if (!HasMark) return;
            IReadOnlyList<CommandQueue.Entry> history = CommandQueue.History;
            if (history.Count < s_HistoryCursor)
            {
                // The history was cleared without a reopen of ours: the city is not the marked one any more.
                Forget();
                return;
            }

            // Commands that fell out of the kept history before this look count as unreplayable (issue #560).
            Unreplayable += System.Math.Max(0, CommandQueue.HistoryStart - s_HistoryCursor);
            for (int i = System.Math.Max(s_HistoryCursor, CommandQueue.HistoryStart); i < history.Count; i++)
            {
                ReplayAction action = ReplayAction.From(history[i], s_Ids);
                if (action == null) Unreplayable++;
                else s_Actions.Add(action);
            }

            s_HistoryCursor = history.Count;
        }

        /// <summary>Ends the replays and opens the city again from the save taken at the start.</summary>
        static void Stop(string failed)
        {
            s_Run?.Dispose();
            s_Run = null;
            s_Without = null;
            SaveFile city = s_City;
            s_City = null;
            if (city == null)
            {
                return;
            }

            var errors = new List<string>();
            s_Reopening = true;
            if (s_CityUnsaved) SaveGames.StayUnsavedOnReopen();
            bool started = GameFlow.ReopenCity(city, errors, () =>
            {
                s_Reopening = false;
                World world = World.DefaultGameObjectInjectionWorld;
                if (HasMark && world != null && world.IsCreated)
                {
                    // Same city, new entities: the ids of what was marked are the same.
                    s_World = world;
                    s_Ids = ReplayAction.IdsOf(world.EntityManager);
                    s_HistoryCursor = CommandQueue.History.Count;
                }

                ShowOnOpen = true;
                if (failed != null)
                {
                    NotificationFeed.Post(city.Header.CalendarMs, NotificationArea.General, Importance.Warning,
                        Translations.T("The before and after comparison failed"), failed);
                }
            });
            if (!started)
            {
                s_Reopening = false;
                Debug.LogError("OpenSkylines: the city could not be reopened after the before and after comparison: " + string.Join(" ", errors));
            }
        }

        /// <summary>Ticks of one game day at the marked city's pace.</summary>
        public static long DayTicks()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return 0;
            using EntityQuery q = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return q.TryGetSingleton(out SimClock clock) ? BeforeAfter.TicksPerDay(clock.CalendarMsPerTick) : 0;
        }

        /// <summary>Runs <see cref="Update"/> every frame, across scene loads.</summary>
        sealed class Driver : MonoBehaviour
        {
            static Driver s_Instance;

            public static void Ensure()
            {
                if (s_Instance != null) return;
                var go = new GameObject("Before and after");
                DontDestroyOnLoad(go);
                s_Instance = go.AddComponent<Driver>();
            }

            void Update() => BeforeAfterSession.Update();
        }

        // Enter Play Mode runs without a domain reload, so static state must be reset by hand.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Run = null;
            s_City = null;
            s_Reopening = false;
            ShowOnOpen = false;
            Forget();
        }
    }
}
