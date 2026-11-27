using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Sky;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Trees swaying in the wind (#386): a cheap transform sway, a shear about
    /// the model's base that bends it downwind and to and fro
    /// (<see cref="LivingMotion.Sway"/>), so it costs one matrix per instance
    /// and keeps GPU instancing. It moves every part driven by <c>wind</c>
    /// that <see cref="WindParts"/> does not (flags, vanes, rotors) and that
    /// has no built-in motion or registered mover
    /// (<see cref="AnimatedParts.Register"/>): a tree's whole model
    /// (<see cref="LivingMotion.SwaysAsTree"/>, implied for trees that declare
    /// no parts) or a part an asset declares, such as <c>crown:wind</c>.
    /// The strength is the pose's <see cref="AnimationInputs.Wind"/> (still
    /// in a calm), the direction the weather's (<see cref="WindField.Now"/>).
    /// Presentation only.
    /// </summary>
    public static class WindSway
    {
        static double s_SampledAt = double.NaN;
        static double s_ToX = 1.0, s_ToZ = 0.0;

        /// <summary>Whether this part sways here (and not by <see cref="WindParts"/>, a built-in motion or a registered mover).</summary>
        public static bool Sways(in AssetModel.Part part) =>
            part.Driver == AnimationDriver.Wind && part.Motion == PartMotion.None
            && WindParts.KindOf(part.Node) == WindParts.Kind.None && !AnimatedParts.TryGetMover(part.Node, out _);

        /// <summary>
        /// The bend of an instance standing at <paramref name="world"/>, in
        /// world space about its base (the model's origin): put it in front of
        /// the part's matrix. Identity in a calm.
        /// </summary>
        public static Matrix4x4 Bend(in Matrix4x4 world, in ModelPose pose)
        {
            float wind = pose.Drivers.Wind;
            if (!(wind > 0f)) return Matrix4x4.identity;
            double now = pose.Drivers.Seconds;
            if (now != s_SampledAt)
            {
                // Once a frame: every instance of a frame shares the clock.
                s_SampledAt = now;
                WindSample sample = WindField.Now(now);
                if (sample.Speed > 0f) LivingMotion.BlowingTowards(sample.FromDegrees, out s_ToX, out s_ToZ);
            }

            float bx = world.m03, by = world.m13, bz = world.m23;
            double seconds = now - LivingMotion.GustDelay(bx, bz, s_ToX, s_ToZ);
            LivingMotion.Sway(wind, seconds, out double along, out double across);
            // Along the wind, and across it (90 degrees to its right).
            float sx = (float)(along * s_ToX + across * s_ToZ);
            float sz = (float)(along * s_ToZ - across * s_ToX);
            Matrix4x4 m = Matrix4x4.identity;
            m.m01 = sx;
            m.m03 = -sx * by;
            m.m21 = sz;
            m.m23 = -sz * by;
            return m;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_SampledAt = double.NaN;
            s_ToX = 1.0;
            s_ToZ = 0.0;
        }
    }
}
