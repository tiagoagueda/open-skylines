using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Economy;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Roller shutters and everything else a building opens and shuts by its
    /// opening hours (issue #384). A building's <c>hours</c> driver
    /// (<see cref="AnimationDriver.Hours"/>) reads the real hours of the firm
    /// working in it (<see cref="SiteOpenHours"/>, from
    /// <see cref="EconomyWorld.Firms"/>), easing over two calendar minutes;
    /// a building with no firm keeps the generic table
    /// (<see cref="ModelMotion.PlaceOpen"/>, 7:00 to 21:00).
    ///
    /// <para>The mover for parts named <c>shutter</c> (<c>shutter.001</c>,
    /// <c>shutter_left</c>...): model the shutter down (shut) with its node's
    /// origin at its top edge, under the roller box; as the place opens it
    /// rolls up into the box, shrinking towards the origin, and comes down
    /// again at closing. Presentation only: reads the economy, never writes it.</para>
    /// </summary>
    public static class Shutters
    {
        /// <summary>The part name the shutter mover is registered for.</summary>
        public const string Node = "shutter";

        /// <summary>What is left showing under the box when a shutter is fully up, as a share of its height.</summary>
        public const float RolledUp = 0.04f;

        static readonly SiteOpenHours s_Hours = new SiteOpenHours();
        static int s_CheckedFrame = -1;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Init() => EnsureRegistered();

        /// <summary>Registers the shutter mover unless one is already there (after <see cref="AnimatedParts.ClearMovers"/>, say).</summary>
        public static void EnsureRegistered()
        {
            if (!AnimatedParts.TryGetMover(Node, out _)) AnimatedParts.Register(Node, Move);
        }

        /// <summary>A shutter's transform about its top edge: full height when shut (0), rolled up into its box when open (1).</summary>
        public static Matrix4x4 Move(float open, double seconds, float height)
        {
            float down = Mathf.Lerp(1f, RolledUp, Mathf.Clamp01(open));
            return Matrix4x4.Scale(new Vector3(1f, down, 1f));
        }

        /// <summary>
        /// The premises to read opening hours from for a model: its site id
        /// when the asset declares anything driven by <c>hours</c> (a part or a
        /// living effect), else -1 so drawing it costs nothing more.
        /// </summary>
        public static int SiteFor(AssetModel model, int siteId)
        {
            if (siteId < 0 || model == null) return -1;
            AssetAnimation anim = model.Asset?.Definition?.Animation;
            if (anim == null) return -1;
            foreach (AnimatedPart p in anim.Parts)
            {
                if (p.Driver == AnimationDriver.Hours) return siteId;
            }

            foreach (AnimationEffect e in anim.Living)
            {
                if (e.Driver == AnimationDriver.Hours) return siteId;
            }

            return -1;
        }

        /// <summary>
        /// The pose of a building on premises <paramref name="siteId"/>: the
        /// standing pose with its <c>hours</c> driver from the firm there, when
        /// one works there; the standing pose (the generic table) otherwise.
        /// </summary>
        public static ModelPose PoseFor(in ModelPose standing, int siteId, long calendarMs)
        {
            if (siteId < 0) return standing;
            if (s_CheckedFrame != Time.frameCount)
            {
                s_CheckedFrame = Time.frameCount;
                EnsureRegistered();
                s_Hours.RefreshIfStale(EconomySession.Current, calendarMs);
            }

            return s_Hours.TryOpenAmount(siteId, calendarMs, out float open)
                ? standing.WithDrivers(standing.Drivers.WithHours(open))
                : standing;
        }

        /// <summary>
        /// Whether the premises are open now, 0 to 1, or <paramref name="fallback"/>
        /// when no firm works there: for lit shop windows and signs to follow
        /// the same hours as the shutters.
        /// </summary>
        public static float OpenNow(int siteId, long calendarMs, float fallback)
        {
            if (siteId < 0) return fallback;
            s_Hours.RefreshIfStale(EconomySession.Current, calendarMs);
            return s_Hours.OpenAmount(siteId, calendarMs, fallback);
        }
    }
}
