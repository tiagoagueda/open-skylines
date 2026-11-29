using System;
using OpenSkylines.Core.Calendar;
using OpenSkylines.Core.Notifications;

namespace OpenSkylines.Simulation
{
    /// <summary>
    /// "Run until something needs me" (issue #635; the mechanism "run to the
    /// next event" of #710 uses too): runs at the fastest speed until a
    /// notification of at least a chosen importance arrives, then pauses, with
    /// the speed the player had before ready to resume at. Choosing any pace
    /// (<see cref="GameSpeed.Chosen"/>) or leaving the city ends it.
    ///
    /// It only sets the pace, never what a tick does. In a multiplayer game it
    /// asks for the shared pace like the speed button, so only the host's
    /// request is carried out; the pause is requested by <see cref="Flush"/>,
    /// outside the tick that posted the notification (a command queued inside a
    /// tick counts as the simulation's own and would stay on this machine).
    /// Not saved. Main thread only.
    /// </summary>
    public static class RunUntil
    {
        static readonly RunUntilWatch s_Watch = new RunUntilWatch();
        static bool s_WasPaused;
        static int s_SpeedBefore = 1;
        static bool s_PausePending;

        /// <summary>A run is on.</summary>
        public static bool Active => s_Watch.Armed;

        /// <summary>The least important notification that ends the run.</summary>
        public static Importance Minimum => s_Watch.Minimum;

        /// <summary>The importance <see cref="Toggle"/> runs to when not told: warnings, unless the UI says the player chose another (issue #710).</summary>
        public static Func<Importance> Preferred { get; set; }

        /// <summary>The speed to leave ready when something else pauses the game: the one from before a run that is on (or whose pause is still to be sent), else the current one.</summary>
        public static int ResumeSpeed => Active || s_PausePending ? s_SpeedBefore : GameSpeed.Multiplier;

        /// <summary>What may end a run, beyond its importance; null for everything. The UI sets it to leave out muted advisors.</summary>
        public static Func<Notification, bool> Wanted { get; set; }

        /// <summary>A run started or ended, however it ended.</summary>
        public static event Action Changed;

        /// <summary>A notification ended the run. Raised in the middle of whatever posted it, perhaps a tick.</summary>
        public static event Action<Notification> Stopped;

        /// <summary>
        /// Starts a run (or changes its importance). False when the pace
        /// cannot be set: a multiplayer game that takes no requests now.
        /// </summary>
        public static bool Start(Importance minimum = Importance.Warning)
        {
            if (GameSpeed.Shared && GameSpeed.RequestPace == null)
            {
                return false;
            }

            if (!Active)
            {
                s_WasPaused = GameSpeed.Paused;
                s_SpeedBefore = GameSpeed.Multiplier;
                s_PausePending = false;
                GameSpeed.Set(false, GameSpeed.Fastest);
                GameSpeed.Chosen += Abandon;
                GameSpeed.SharedPaceApplied += OnSharedPace;
                NotificationFeed.Posted += OnPosted;
                NotificationFeed.Cleared += Abandon;
            }

            s_Watch.Arm(minimum);
            Changed?.Invoke();
            return true;
        }

        /// <summary>Ends the run by the player's own choice, going back to the pace from before it.</summary>
        public static void Cancel()
        {
            if (!Active)
            {
                return;
            }

            Abandon();
            GameSpeed.Set(s_WasPaused, s_SpeedBefore);
        }

        /// <summary>Starts a run, or cancels the one on.</summary>
        public static void Toggle(Importance? minimum = null)
        {
            if (Active) Cancel();
            else Start(minimum ?? Preferred?.Invoke() ?? Importance.Warning);
        }

        /// <summary>Ends the run and leaves the pace as it is.</summary>
        public static void Abandon()
        {
            if (!Active)
            {
                return;
            }

            s_Watch.Disarm();
            Detach();
            Changed?.Invoke();
        }

        /// <summary>Sends a multiplayer game's pending pause request. Call every frame, outside simulation ticks.</summary>
        public static void Flush()
        {
            if (s_PausePending && !SimTickGate.InTick)
            {
                s_PausePending = false;
                GameSpeed.Set(true, s_SpeedBefore);
            }
        }

        static void OnPosted(Notification n)
        {
            if (!s_Watch.Offer(n.Importance, Wanted?.Invoke(n) ?? true))
            {
                return;
            }

            Detach();
            if (GameSpeed.Shared && SimTickGate.InTick)
            {
                s_PausePending = true;
            }
            else
            {
                // On this machine the rate manager runs no tick after this one.
                GameSpeed.Set(true, s_SpeedBefore);
            }

            Changed?.Invoke();
            Stopped?.Invoke(n);
        }

        // Someone's pace command: another pace than the run's ends it.
        static void OnSharedPace(bool paused, int multiplier)
        {
            if (paused || multiplier != GameSpeed.Fastest)
            {
                Abandon();
            }
        }

        static void Detach()
        {
            GameSpeed.Chosen -= Abandon;
            GameSpeed.SharedPaceApplied -= OnSharedPace;
            NotificationFeed.Posted -= OnPosted;
            NotificationFeed.Cleared -= Abandon;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Watch.Disarm();
            Detach();
            s_PausePending = false;
            Preferred = null;
            Wanted = null;
            Changed = null;
            Stopped = null;
        }
    }
}
