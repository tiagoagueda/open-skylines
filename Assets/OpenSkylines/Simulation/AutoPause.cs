using System;
using OpenSkylines.Core.Notifications;
using OpenSkylines.Core.Politics;

namespace OpenSkylines.Simulation
{
    /// <summary>
    /// The auto-pause rules (issue #709): pauses the game when a new
    /// notification is an alert of a kind the player chose in the settings
    /// (<see cref="Choices"/>), and keeps what paused it for the "paused"
    /// banner (issue #639).
    ///
    /// Like <see cref="RunUntil"/> it only sets the pace, never what a tick
    /// does. In a multiplayer game only the player who may set the shared pace
    /// (<c>game.pace</c>) pauses it, for everyone, and the request is sent by
    /// <see cref="Flush"/>, outside the tick that posted the notification.
    /// Not saved. Main thread only.
    /// </summary>
    public static class AutoPause
    {
        static bool s_Attached;
        static bool s_Pending;
        static bool s_WasPaused;

        /// <summary>The alerts that pause the game; null (nobody set it) for none.</summary>
        public static Func<PauseChoices> Choices { get; set; }

        /// <summary>The title of the notification that paused the game, or null. Forgotten once time runs again.</summary>
        public static string Reason { get; private set; }

        /// <summary>Whether this player may pause and resume: always on their own, in a multiplayer game only with the shared pace's permission.</summary>
        public static bool MayPause => !GameSpeed.Shared || (GameSpeed.RequestPace != null && GovernanceSession.LocalMay(Permissions.GamePace));

        /// <summary>Starts listening to the timeline (a city opened).</summary>
        public static void Attach()
        {
            Detach();
            NotificationFeed.Posted += OnPosted;
            NotificationFeed.Cleared += Forget;
            s_Attached = true;
        }

        public static void Detach()
        {
            if (s_Attached)
            {
                NotificationFeed.Posted -= OnPosted;
                NotificationFeed.Cleared -= Forget;
                s_Attached = false;
            }

            Forget();
        }

        /// <summary>Records what stopped the game when something else paused it (a run to the next notification).</summary>
        public static void Explain(Notification n) => Reason = n.Title;

        /// <summary>
        /// Call every frame, outside simulation ticks: sends a multiplayer
        /// game's pending pause, and forgets the reason once time runs again.
        /// </summary>
        public static void Flush()
        {
            if (s_Pending && !SimTickGate.InTick)
            {
                s_Pending = false;
                GameSpeed.Set(true, RunUntil.ResumeSpeed);
            }

            bool paused = GameSpeed.Paused;
            if (s_WasPaused && !paused)
            {
                Reason = null;
            }

            s_WasPaused = paused;
        }

        static void OnPosted(Notification n)
        {
            if (Choices == null || !Choices().ShouldPause(n.Alert, GameSpeed.Paused, MayPause))
            {
                return;
            }

            Reason = n.Title;
            if (GameSpeed.Shared && SimTickGate.InTick)
            {
                s_Pending = true;
            }
            else
            {
                // On this machine the rate manager runs no tick after this one. A run to a
                // notification ends here too, with the speed from before it to resume at.
                GameSpeed.Set(true, RunUntil.ResumeSpeed);
            }
        }

        static void Forget()
        {
            s_Pending = false;
            s_WasPaused = false;
            Reason = null;
        }

        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_Attached = false;
            Choices = null;
            Forget();
        }
    }
}
