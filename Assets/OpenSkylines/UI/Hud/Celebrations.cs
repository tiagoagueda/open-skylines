using System;
using System.Collections.Generic;

namespace OpenSkylines.UI
{
    /// <summary>
    /// The celebrations waiting to be shown (docs/ACHIEVEMENTS.md
    /// "Celebration"): one banner at a time, each for
    /// <see cref="BannerSeconds"/> of real time. Several at once (a grown city
    /// opened with a new profile) do not queue for minutes: past
    /// <see cref="MaxWaiting"/> they are only counted, in
    /// <see cref="More"/>. Unity-free, tested in .NET (<c>CelebrationTests</c>).
    /// </summary>
    public sealed class CelebrationQueue<T>
    {
        public const float BannerSeconds = 9f;
        public const int MaxWaiting = 3;

        readonly Queue<T> m_Waiting = new Queue<T>();
        float m_Shown;

        public bool Showing { get; private set; }

        /// <summary>The one on screen; meaningful while <see cref="Showing"/>.</summary>
        public T Current { get; private set; }

        /// <summary>Earned but with no banner of their own: the timeline lists them.</summary>
        public int More { get; private set; }

        /// <summary>Adds one; true when it is shown at once.</summary>
        public bool Add(T celebration)
        {
            if (!Showing)
            {
                Show(celebration);
                return true;
            }

            if (m_Waiting.Count < MaxWaiting) m_Waiting.Enqueue(celebration);
            else More++;
            return false;
        }

        /// <summary>Passes <paramref name="seconds"/> of real time; true when what is on screen changed.</summary>
        public bool Pass(float seconds)
        {
            if (!Showing) return false;
            m_Shown += seconds;
            if (m_Shown < BannerSeconds) return false;
            Dismiss();
            return true;
        }

        /// <summary>The player closes the banner: the next one waiting comes, if any.</summary>
        public void Dismiss()
        {
            if (m_Waiting.Count > 0)
            {
                Show(m_Waiting.Dequeue());
                return;
            }

            Showing = false;
            Current = default;
            More = 0;
        }

        void Show(T celebration)
        {
            Current = celebration;
            Showing = true;
            m_Shown = 0f;
        }
    }

    /// <summary>What a camera view is, as far as a glance cares: where it looks, from which side and how close.</summary>
    public readonly struct GlanceView
    {
        public readonly float X, Z, Yaw, Distance, Tilt;

        public GlanceView(float x, float z, float yaw, float distance, float tilt)
        {
            X = x;
            Z = z;
            Yaw = yaw;
            Distance = distance;
            Tilt = tilt;
        }

        /// <summary>True when nobody has moved the camera between the two.</summary>
        public bool Same(in GlanceView o) =>
            Math.Abs(X - o.X) < 0.5f && Math.Abs(Z - o.Z) < 0.5f && Math.Abs(Yaw - o.Yaw) < 0.5f &&
            Math.Abs(Distance - o.Distance) < 0.5f && Math.Abs(Tilt - o.Tilt) < 0.5f;
    }

    /// <summary>
    /// The camera's glance at what earned an achievement: it goes there, holds
    /// for <see cref="HoldSeconds"/> and comes back. It is the player's camera
    /// first: once they move it, or ask it to stay, it is left where it is.
    /// Local to this machine; never touches the simulation.
    /// </summary>
    public sealed class CameraGlance
    {
        public const float HoldSeconds = 4f;

        /// <summary>How close the glance looks from, metres.</summary>
        public const float Distance = 350f;

        float m_Held;
        GlanceView m_There;

        public bool Looking { get; private set; }

        /// <summary>The view to come back to.</summary>
        public GlanceView Home { get; private set; }

        /// <summary>Whether the camera may be moved now: only when asked for, with a place to see, and the player not busy with it.</summary>
        public static bool May(bool enabled, bool hasCause, bool cameraTaken, bool toolActive) =>
            enabled && hasCause && !cameraTaken && !toolActive;

        /// <summary>The camera was sent from <paramref name="home"/> to <paramref name="there"/>. A glance during a glance keeps the first home.</summary>
        public void Begin(in GlanceView home, in GlanceView there)
        {
            if (!Looking || !home.Same(m_There)) Home = home;
            m_There = there;
            m_Held = 0f;
            Looking = true;
        }

        /// <summary>Passes real time with the camera heading to <paramref name="now"/>; true when it should go back to <see cref="Home"/>.</summary>
        public bool Pass(in GlanceView now, float seconds)
        {
            if (!Looking) return false;
            if (!now.Same(m_There))
            {
                Looking = false; // the player took the camera
                return false;
            }

            m_Held += seconds;
            if (m_Held < HoldSeconds) return false;
            Looking = false;
            return true;
        }

        /// <summary>"Stay here": the camera is left where it is.</summary>
        public void Stay() => Looking = false;
    }
}
