using System;
using System.Collections.Concurrent;
using System.Threading;
using OpenSkylines.Core.Localization;
using UnityEngine;

namespace OpenSkylines.Presentation.Audio
{
    /// <summary>
    /// The music other apps play (Spotify, a browser, foobar2000, Rhythmbox...),
    /// reached through the operating system so the game's music controls can
    /// pause and skip it without leaving the game. One backend per system
    /// (<see cref="IExternalMediaSession"/>): Windows' media transport
    /// controls, falling back to media keys; MPRIS on Linux; media keys on
    /// macOS. The backend lives on a worker thread that polls it twice a second
    /// and runs the button presses, so a slow app never stalls a frame; the
    /// main thread only reads the latest <see cref="Info"/>.
    ///
    /// <see cref="Source"/> is the player's choice; <see cref="Controlling"/>
    /// says whether the controls point here now, and while they do the game's
    /// music is quiet (<see cref="MusicPlayer.Yielding"/>). Sound never touches
    /// the simulation, so none of this matters for determinism.
    /// </summary>
    public static class SystemMedia
    {
        const int PollMs = 500;
        const int AfterCommandMs = 150;
        const float HoldSeconds = 2.5f;

        /// <summary>One run of the worker thread; a stopped one may still be finishing a call, and writes nothing.</summary>
        sealed class Worker
        {
            public readonly ConcurrentQueue<Action<IExternalMediaSession>> Commands = new ConcurrentQueue<Action<IExternalMediaSession>>();
            public readonly AutoResetEvent Wake = new AutoResetEvent(false);
            public volatile bool Stop;
            public volatile ExternalMediaInfo Info = ExternalMediaInfo.Nothing;
            public volatile string Backend;
            public volatile string Problem;
            public volatile bool Available;
            public volatile bool KnowsWhatIsPlaying;
            public volatile bool Ready;
        }

        static MusicSource s_Source = MusicSource.Game;
        static Worker s_Worker;
        static ExternalMediaInfo s_Seen = ExternalMediaInfo.Nothing;
        static bool s_Controlling;
        static bool s_PausedFromGame;
        static bool s_Logged;
        static float s_ControllingUntil;

        /// <summary>Raised on the main thread when what plays, or where the controls point, changes.</summary>
        public static event Action Changed;

        /// <summary>The player's choice (settings, Music tab; console <c>music source</c>).</summary>
        public static MusicSource Source
        {
            get => s_Source;
            set
            {
                if (s_Source == value) return;
                s_Source = value;
                s_PausedFromGame = false;
                if (value == MusicSource.Game) StopWorker();
                Update();
                Changed?.Invoke();
            }
        }

        /// <summary>What the other app plays, as last polled.</summary>
        public static ExternalMediaInfo Info => s_Worker?.Info ?? ExternalMediaInfo.Nothing;

        /// <summary>Whether the controls point at the other app now (otherwise at the game's playlist).</summary>
        public static bool Controlling => s_Controlling;

        /// <summary>Whether the system tells what plays (false: media keys, or not started).</summary>
        public static bool KnowsWhatIsPlaying => s_Worker != null && s_Worker.KnowsWhatIsPlaying;

        /// <summary>
        /// One line for the console, the settings and the log: which
        /// integration is in use, or why there is none (the reason itself
        /// comes from the system, in English).
        /// </summary>
        public static string Status
        {
            get
            {
                Worker w = s_Worker;
                if (s_Source == MusicSource.Game) return Translations.T("Off: the controls play the game's music.");
                if (w == null || !w.Ready) return Translations.T("Starting.");
                if (!w.Available) return Translations.T("Not available ({0}); the game's music plays instead.", w.Problem ?? "?");
                if (!w.KnowsWhatIsPlaying)
                {
                    return w.Problem == null
                        ? Translations.T("{0}: the buttons work, but the system does not say what plays.", w.Backend)
                        : Translations.T("{0}: the buttons work, but the system does not say what plays ({1}).", w.Backend, w.Problem);
                }

                return w.Backend + "."; // a technical name ("MPRIS (D-Bus)"), the same in every language
            }
        }

        public static void PlayPause()
        {
            // Pausing the other app from the game keeps the controls on it in Automatic, so play can resume it.
            if (Info.Playback == ExternalPlayback.Playing) s_PausedFromGame = true;
            Enqueue(b => b.PlayPause());
        }

        public static void Next() => Enqueue(b => b.Next());

        public static void Previous() => Enqueue(b => b.Previous());

        static void Enqueue(Action<IExternalMediaSession> command)
        {
            Worker w = s_Worker;
            if (w == null) return;
            w.Commands.Enqueue(command);
            w.Wake.Set();
        }

        /// <summary>
        /// Main thread, every frame (from <see cref="MusicPlayer"/>): picks up
        /// what the worker saw, decides where the controls point and keeps the
        /// game's music quiet while the other app has them.
        /// </summary>
        public static void Update()
        {
            if (s_Source != MusicSource.Game && s_Worker == null && Application.isPlaying)
            {
                StartWorker();
            }

            Worker w = s_Worker;
            ExternalMediaInfo info = Info;
            if (w != null && w.Ready && !s_Logged)
            {
                s_Logged = true;
                Debug.Log("OpenSkylines: system media: " + Status);
            }

            // Resumed (from the game or the app), or gone: an ordinary session again.
            if (info.Playback == ExternalPlayback.Playing && s_Seen.Playback != ExternalPlayback.Playing
                || info.Playback == ExternalPlayback.Stopped || !info.HasSession && s_Seen.HasSession)
            {
                s_PausedFromGame = false;
            }

            bool available = w != null && w.Available;
            bool controlling = SystemMediaRules.ControlsSystem(s_Source, available, w != null && w.KnowsWhatIsPlaying, info.Playback, s_PausedFromGame);

            // In Automatic, a moment without music (the app changing track) must not bring the game's music in.
            float now = Time.unscaledTime;
            if (controlling || !available || s_Source != MusicSource.Automatic) s_ControllingUntil = controlling ? now + HoldSeconds : 0f;
            else if (s_Controlling && now < s_ControllingUntil) controlling = true;

            bool changed = controlling != s_Controlling || !info.Equals(s_Seen);
            s_Controlling = controlling;
            s_Seen = info;

            if (MusicPlayer.HasInstance) MusicPlayer.Instance.Yielding = controlling;
            if (changed) Changed?.Invoke();
        }

        static IExternalMediaSession CreateBackend(RuntimePlatform platform)
        {
            switch (platform)
            {
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.WindowsEditor:
                {
                    var controls = new WindowsMediaSession();
                    if (controls.IsAvailable) return controls;
                    controls.Dispose();
                    return new WindowsMediaKeys(controls.Problem);
                }
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.LinuxEditor:
                    return new MprisMediaSession();
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.OSXEditor:
                    return new MacMediaKeys();
                default:
                    return null;
            }
        }

        static void StartWorker()
        {
            var worker = new Worker();
            s_Worker = worker;
            s_Logged = false;
            RuntimePlatform platform = Application.platform;
            new Thread(() => Work(worker, platform)) { IsBackground = true, Name = "OpenSkylines system media" }.Start();
        }

        static void StopWorker()
        {
            Worker w = s_Worker;
            if (w == null) return;
            s_Worker = null;
            w.Stop = true;
            w.Wake.Set();
        }

        static void Work(Worker worker, RuntimePlatform platform)
        {
            IExternalMediaSession backend = null;
            try
            {
                backend = CreateBackend(platform);
                worker.Backend = backend?.Name;
                worker.Available = backend != null && backend.IsAvailable;
                worker.KnowsWhatIsPlaying = worker.Available && backend.KnowsWhatIsPlaying;
                worker.Problem = backend == null ? "no integration for " + platform
                    : backend is WindowsMediaKeys keys ? keys.Why
                    : backend.Problem;
                worker.Ready = true;
                if (!worker.Available) return;

                while (!worker.Stop)
                {
                    bool acted = false;
                    while (!worker.Stop && worker.Commands.TryDequeue(out Action<IExternalMediaSession> command))
                    {
                        command(backend);
                        acted = true;
                    }

                    // Give the app a moment to change track before reading it again.
                    if (acted) Thread.Sleep(AfterCommandMs);
                    if (worker.Stop) break;
                    if (backend.KnowsWhatIsPlaying) worker.Info = backend.Poll();
                    worker.Wake.WaitOne(PollMs);
                }
            }
            catch (Exception e)
            {
                // Never let the integration take the game down: give up on it until the source changes.
                worker.Problem = e.GetType().Name + ": " + e.Message;
                worker.Info = ExternalMediaInfo.Nothing;
                worker.Available = false;
                worker.Ready = true;
            }
            finally
            {
                backend?.Dispose();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            StopWorker();
            s_Source = MusicSource.Game;
            s_Seen = ExternalMediaInfo.Nothing;
            s_Controlling = false;
            s_PausedFromGame = false;
            Changed = null;
            Application.quitting -= StopWorker;
            Application.quitting += StopWorker;
        }
    }
}
