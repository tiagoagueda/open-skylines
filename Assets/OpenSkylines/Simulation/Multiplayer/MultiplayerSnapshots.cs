using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using OpenSkylines.Core;
using OpenSkylines.Core.Modding;
using OpenSkylines.Core.Multiplayer;
using OpenSkylines.Core.Net;
using OpenSkylines.Core.Politics;
using OpenSkylines.Core.Saving;
using OpenSkylines.Core.Terrain;
using Unity.Entities;
using Debug = UnityEngine.Debug;

namespace OpenSkylines.Simulation.Multiplayer
{
    /// <summary>What <see cref="MultiplayerSnapshots.Load"/> did, handed to its callback.</summary>
    public sealed class SnapshotLoadResult
    {
        /// <summary>True when the game is open, at <see cref="Tick"/>, with this machine's player set.</summary>
        public bool Ok;

        /// <summary>The session's tick the snapshot was taken before, which the session runs next (from <see cref="MultiplayerSnapshots.RestoreInto"/>: the save's clock tick).</summary>
        public ulong Tick;

        /// <summary>This machine's player, now <c>GovernanceSession.LocalPlayer</c>.</summary>
        public int LocalPlayer;

        /// <summary>The save as loaded (its map folder made local), or null when it could not be read.</summary>
        public SaveFile File;

        /// <summary>Why it failed (English; translate with <c>Translations.T</c> to show).</summary>
        public readonly List<string> Errors = new List<string>();

        /// <summary>Real time from receiving the bytes to the open city, ms.</summary>
        public double Milliseconds;
    }

    /// <summary>
    /// Saves to and from bytes for multiplayer (issue #373; docs/MULTIPLAYER.md,
    /// "Join in progress"): the provider the coordinator answers a joiner's
    /// save request with (<see cref="TryCapture"/>, behind
    /// <c>MultiplayerRuntime.SnapshotProvider</c>), and the loader a joiner
    /// opens the save it received with (<see cref="Load"/>, behind
    /// <c>MultiplayerRuntime.SnapshotLoader</c>) before the runtime catches up
    /// on the held turns. The same pair starts a game (every player but the
    /// coordinator loads its first save) and resyncs a diverged peer (the
    /// desync code has the session send it a fresh snapshot, which it loads
    /// as a joiner does): call <see cref="TryCapture"/> and <see cref="Load"/>
    /// (or <see cref="RestoreInto"/> into a world already on the same map) for
    /// that too. The runtime puts the shared pace in front of these bytes.
    ///
    /// <para>The bytes are an ordinary save (<see cref="SaveSnapshot"/>), made
    /// by the save menu's own code and opened by the load dialog's own flow;
    /// those live in the UI layer, which installs <see cref="CaptureFile"/>,
    /// <see cref="OpenFile"/> and <see cref="PendingCommands"/>
    /// (<c>UI/Saves/MultiplayerSnapshotHooks.cs</c>). Main thread only.</para>
    /// </summary>
    public static class MultiplayerSnapshots
    {
        // ---------------------------------------------------------------- hooks (installed by the UI layer)

        /// <summary>
        /// Builds the save of the running city, header and sections, as the
        /// save menu does (<c>SaveGames.Capture</c>). Null: a bare header from
        /// the clock and every section (tests, tools).
        /// </summary>
        public static Func<EntityManager, List<string>, SaveFile> CaptureFile;

        /// <summary>
        /// Opens a save as the load dialog does, from memory (<c>GameFlow.OpenSessionSave</c>):
        /// returns false with errors when it fails at once; otherwise calls
        /// <c>opened</c> once the city runs (it may already have, before
        /// returning), or <c>failed</c> with errors when it fails later.
        /// </summary>
        public delegate bool OpenSaveHandler(SaveFile file, List<string> errors, Action opened, Action<List<string>> failed);

        /// <summary>The load flow (see <see cref="OpenSaveHandler"/>); null until the UI installs it.</summary>
        public static OpenSaveHandler OpenFile;

        /// <summary>
        /// Commands this machine holds that no turn carries: queued by the
        /// simulation during the last tick, to apply at the next one
        /// (<c>CommandQueue.PendingCount</c>). A save does not hold them, so
        /// no snapshot is taken while there are any.
        /// </summary>
        public static Func<int> PendingCommands;

        // ---------------------------------------------------------------- what happened

        /// <summary>Why the last <see cref="TryCapture"/> could not take a snapshot yet, or null.</summary>
        public static string NotReady { get; private set; }

        /// <summary>Size of the last snapshot taken, bytes.</summary>
        public static int LastSnapshotBytes { get; private set; }

        /// <summary>Real time the last snapshot took to make (sections and compression), ms.</summary>
        public static double LastCaptureMs { get; private set; }

        /// <summary>
        /// Persistent ids the last snapshot handed to entities that had none
        /// (normally 0). Only this machine assigned them, so the others may
        /// number those entities differently: a desync risk, logged.
        /// </summary>
        public static ulong LastCaptureAssignedIds { get; private set; }

        /// <summary>True from <see cref="Load"/> until its callback: the runtime must not run ticks meanwhile.</summary>
        public static bool IsLoading { get; private set; }

        /// <summary>After a snapshot loaded (or failed to), before the runtime goes on.</summary>
        public static event Action<SnapshotLoadResult> Loaded;

        // ---------------------------------------------------------------- provider

        /// <summary>
        /// Saves the running city to bytes for a joiner: the exact state the
        /// session's next tick (<see cref="LockstepSession.NextTick"/>) starts
        /// from, when called between ticks (the session's tick and the game
        /// clock's differ by an offset every machine shares: turns run on while
        /// the game is paused). False, with <paramref name="notReady"/>, when it
        /// cannot be taken now: there is no city, a game is still loading, or
        /// commands the save would not hold wait for the next tick (try again
        /// at the next tick boundary). Changes nothing in the city, except for
        /// persistent ids an entity lacked (<see cref="LastCaptureAssignedIds"/>).
        /// </summary>
        public static bool TryCapture(EntityManager em, out byte[] save, out string notReady)
        {
            save = null;
            notReady = CaptureProblem(em);
            if (notReady == null)
            {
                var stopwatch = Stopwatch.StartNew();
                ulong idsBefore = PersistentIds.PeekNext(em);
                var warnings = new List<string>();
                try
                {
                    SaveFile file = (CaptureFile ?? BareCapture)(em, warnings);
                    TryClock(em, out SimClock clock);
                    file.Header.Tick = clock.Tick;
                    SaveSnapshot.MakeMapFolderPortable(file, ContentRoots());
                    save = SaveSnapshot.ToBytes(file);
                }
                catch (Exception e) when (e is InvalidOperationException || e is IOException || e is InvalidDataException)
                {
                    notReady = e.Message;
                    save = null;
                }

                LastCaptureAssignedIds = PersistentIds.PeekNext(em) - idsBefore;
                if (LastCaptureAssignedIds > 0)
                {
                    Debug.LogWarning($"OpenSkylines: the multiplayer snapshot gave {LastCaptureAssignedIds} entities their first persistent id; other machines may number them differently (docs/SAVES.md, 'Give your entities persistent ids').");
                }

                foreach (string w in warnings)
                {
                    Debug.LogWarning("OpenSkylines: snapshot: " + w);
                }

                stopwatch.Stop();
                LastCaptureMs = stopwatch.Elapsed.TotalMilliseconds;
                if (save != null)
                {
                    LastSnapshotBytes = save.Length;
                }
            }

            NotReady = notReady;
            return save != null;
        }

        static string CaptureProblem(EntityManager em)
        {
            if (IsLoading)
            {
                return "This machine is still loading the game.";
            }

            if (!TryClock(em, out _))
            {
                return "There is no game to send.";
            }

            int pending = PendingCommands?.Invoke() ?? 0;
            return pending > 0 ? $"{pending} commands from the last tick wait for the next one; the snapshot waits for a tick with none." : null;
        }

        /// <summary>The save with a header from the clock only (no packages or ruleset): for tests and tools without the UI.</summary>
        static SaveFile BareCapture(EntityManager em, List<string> warnings)
        {
            TryClock(em, out SimClock clock);
            return new SaveFile
            {
                Header = new SaveHeader
                {
                    Title = "Multiplayer",
                    MapName = MapSession.Name ?? string.Empty,
                    CityName = Core.Setup.GameSetup.Current.CityName,
                    Tick = clock.Tick,
                    CalendarMs = clock.CalendarMs,
                    WorldSeed = clock.WorldSeed,
                },
                Chunks = WorldSaver.Capture(em, SaveRegistry.Sections, warnings),
            };
        }

        // ---------------------------------------------------------------- loader

        /// <summary>The lobby's number of this machine's player: the session's, or <see cref="LobbyState.DedicatedServer"/> for a dedicated server.</summary>
        public static int LocalPlayerOf(LockstepSession session) =>
            session.LocalPlayer == LockstepSession.NoPlayer ? LobbyState.DedicatedServer : session.LocalPlayer;

        /// <summary>
        /// Opens a snapshot received for the session's tick
        /// <paramref name="tick"/> through the game's load flow
        /// (<see cref="OpenFile"/>), from a running city or the menu, and once
        /// the city runs: checks its clock is the save's, and makes
        /// <paramref name="localPlayer"/> this machine's player
        /// (<c>GovernanceSession.LocalPlayer</c>). The shared pace is not here:
        /// the runtime sends it in front of the save and sets it. Then calls
        /// <paramref name="done"/> and <see cref="Loaded"/>; the runtime goes on
        /// from there (the held turns). The bytes are untrusted: bounded, and
        /// the map folder they name is only ever one under this machine's own
        /// content folders.
        /// </summary>
        public static void Load(byte[] save, ulong tick, int localPlayer, Action<SnapshotLoadResult> done)
        {
            var result = new SnapshotLoadResult { Tick = tick, LocalPlayer = localPlayer };
            var stopwatch = Stopwatch.StartNew();
            if (IsLoading)
            {
                result.Errors.Add("A game is already loading.");
                Report(result, done);
                return;
            }

            if (!TryRead(save, out SaveFile file, result.Errors))
            {
                Report(result, done);
                return;
            }

            result.File = file;
            if (OpenFile == null)
            {
                result.Errors.Add("This game cannot open a save here.");
                Report(result, done);
                return;
            }

            IsLoading = true;
            bool settled = false;

            void Opened()
            {
                if (settled) return;
                settled = true;
                IsLoading = false;
                Finish(result);
                result.Milliseconds = stopwatch.Elapsed.TotalMilliseconds;
                Report(result, done);
            }

            void Failed(List<string> errors)
            {
                if (settled) return;
                settled = true;
                IsLoading = false;
                if (errors != null) result.Errors.AddRange(errors);
                if (result.Errors.Count == 0) result.Errors.Add("The game could not be opened.");
                result.Milliseconds = stopwatch.Elapsed.TotalMilliseconds;
                Report(result, done);
            }

            bool started;
            var immediate = new List<string>();
            try
            {
                started = OpenFile(file, immediate, Opened, Failed);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                immediate.Add(e.Message);
                started = false;
            }

            if (!started)
            {
                Failed(immediate);
            }
        }

        /// <summary>
        /// Reads a snapshot's bytes: bounded (<see cref="SaveSnapshot.TryRead"/>),
        /// brought to this version's format, its map folder made one of this
        /// machine's. False with errors.
        /// </summary>
        public static bool TryRead(byte[] save, out SaveFile file, List<string> errors)
        {
            if (!SaveSnapshot.TryRead(save, out file, out string problem))
            {
                errors.Add(problem);
                return false;
            }

            try
            {
                SaveMigrations.UpgradeFile(file);
            }
            catch (InvalidDataException e)
            {
                errors.Add(e.Message);
                file = null;
                return false;
            }

            SaveSnapshot.MakeMapFolderLocal(file, ContentRoots());
            return true;
        }

        /// <summary>
        /// Restores a snapshot straight into <paramref name="em"/>, without the
        /// load flow: no packages, map or session state are reset, so the same
        /// map and packages must already be open. For tests, and for a resync
        /// into a world that is otherwise sound. Sets the local player as
        /// <see cref="Load"/> does. False with errors.
        /// </summary>
        public static bool RestoreInto(EntityManager em, byte[] save, int localPlayer, List<string> errors, List<string> warnings)
        {
            if (!TryRead(save, out SaveFile file, errors))
            {
                return false;
            }

            try
            {
                WorldSaver.Restore(em, file.Chunks, SaveRegistry.Sections, warnings);
            }
            catch (InvalidDataException e)
            {
                errors.Add(e.Message);
                return false;
            }

            var result = new SnapshotLoadResult { Tick = file.Header.Tick, LocalPlayer = localPlayer, File = file };
            FinishIn(em, result);
            errors.AddRange(result.Errors);
            return result.Ok;
        }

        static void Finish(SnapshotLoadResult result)
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated)
            {
                result.Errors.Add("The game did not open.");
                return;
            }

            FinishIn(world.EntityManager, result);
        }

        static void FinishIn(EntityManager em, SnapshotLoadResult result)
        {
            // The world must be the one sent: its clock where the save's was.
            if (!TryClock(em, out SimClock clock) || clock.Tick != result.File.Header.Tick)
            {
                result.Errors.Add($"The loaded game is at tick {clock.Tick}, not the save's {result.File.Header.Tick}.");
                return;
            }

            GovernanceSession.LocalPlayer = result.LocalPlayer;
            result.Ok = true;
        }

        static void Report(SnapshotLoadResult result, Action<SnapshotLoadResult> done)
        {
            if (!result.Ok)
            {
                Debug.LogWarning("OpenSkylines: the multiplayer snapshot did not load: " + string.Join(" ", result.Errors));
            }

            done?.Invoke(result);
            Loaded?.Invoke(result);
        }

        // ---------------------------------------------------------------- shared helpers

        /// <summary>
        /// The folders a map may be in on any machine, by a name that is the
        /// same everywhere: a snapshot's map folder travels as one of these
        /// plus a relative path (<see cref="SaveSnapshot.Portable"/>).
        /// </summary>
        public static IReadOnlyList<KeyValuePair<string, string>> ContentRoots()
        {
            string data = UnityEngine.Application.persistentDataPath;
            return new[]
            {
                new KeyValuePair<string, string>("maps", MapStorage.DefaultMapsFolder),
                new KeyValuePair<string, string>("packages", ModPaths.BasePackagesFolder),
                new KeyValuePair<string, string>("mods", ModPaths.UserModsFolder),
                new KeyValuePair<string, string>("cache", Path.Combine(data, "Cache")),
                new KeyValuePair<string, string>("scenarios", Path.Combine(data, "Scenarios")),
                new KeyValuePair<string, string>("exports", Path.Combine(data, "Exports")),
            };
        }

        /// <summary>
        /// <see cref="WorldSaver.StateHash"/> with the map's folder made
        /// portable, so machines that keep the same map in different places
        /// hash alike (the folder is part of <c>core.map</c>). For the desync
        /// check (#372), which decides what else to leave out.
        /// </summary>
        public static ulong PortableStateHash(EntityManager em)
        {
            var file = new SaveFile { Chunks = WorldSaver.Capture(em, SaveRegistry.Sections, new List<string>()) };
            SaveSnapshot.MakeMapFolderPortable(file, ContentRoots());
            return file.ContentHash();
        }

        static bool TryClock(EntityManager em, out SimClock clock)
        {
            using EntityQuery query = em.CreateEntityQuery(ComponentType.ReadOnly<SimClock>());
            return query.TryGetSingleton(out clock);
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            CaptureFile = null;
            OpenFile = null;
            PendingCommands = null;
            NotReady = null;
            IsLoading = false;
            Loaded = null;
            LastSnapshotBytes = 0;
            LastCaptureMs = 0;
            LastCaptureAssignedIds = 0;
        }
    }
}
