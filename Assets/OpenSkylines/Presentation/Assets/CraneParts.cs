using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// Port cranes at work (issue #390): the <c>boom</c>, <c>trolley</c>,
    /// <c>slew</c> and <c>jib</c> an asset declares in [animation] parts
    /// (core.europe-ports: <c>parts = ["boom:use", "trolley:use"]</c>) move by
    /// <see cref="CraneMotion"/> while ships are worked. <see cref="AssetModels"/>
    /// asks here first, with the instance's world matrix, for every declared
    /// part; a name a view registered a mover for with
    /// <see cref="AnimatedParts.Register"/> goes there instead.
    ///
    /// <para>How hard a crane works is the part's driver (<c>use</c>: 1 for
    /// anything drawn with <see cref="ModelPose.Standing"/>, until buildings
    /// have occupancy), or what <see cref="Source"/> says for the place it
    /// stands: the port (issue #213) sets it to whether a ship is being worked
    /// at that berth. It eases over <see cref="CraneMotion.WorkEaseSeconds"/>
    /// of the movement clock, so the boom comes down when a ship berths and
    /// rises when it sails. A jib (or boom) inside a slew turns with it.
    /// Presentation only: nothing here is saved or feeds back.</para>
    /// </summary>
    public static class CraneParts
    {
        /// <summary>How hard the crane standing at (x, z), world metres, is working, 0 idle to 1; false when the caller does not know (the part's driver is used).</summary>
        public delegate bool WorkAt(float x, float z, out float work);

        /// <summary>Where cranes learn whether a ship is being worked beside them: set by the port's view; null until there is one.</summary>
        public static WorkAt Source;

        const int MaxCranes = 4096;

        static readonly Dictionary<long, (float work, double seconds)> s_Work = new Dictionary<long, (float, double)>();

        /// <summary>
        /// The part's place in its model (what <see cref="AssetModel.Part.Local"/>
        /// is at rest), posed by the crane's work; false for a part that is not
        /// a crane's. <paramref name="world"/> is the instance's model-to-world matrix.
        /// </summary>
        public static bool TryPose(in AssetModel.Part part, in ModelPose pose, in Matrix4x4 world, out Matrix4x4 local)
        {
            local = part.Local;
            if (part.Driver == AnimationDriver.Unknown) return false;
            CranePart kind = CraneMotion.PartOf(part.Node);
            if (kind == CranePart.None || AnimatedParts.TryGetMover(part.Node, out _)) return false;

            float x = world.m03, z = world.m23;
            double seconds = pose.Drivers.Seconds;
            float target = pose.Drivers.Value(part.Driver);
            if (Source != null && Source(x, z, out float known)) target = Mathf.Clamp01(known);
            float work = WorkNow(x, z, target, seconds);
            double phase = CraneMotion.PhaseAt(x, z);

            switch (kind)
            {
                case CranePart.Boom:
                {
                    CraneMotion.ContainerCrane(work, seconds, phase, out double boom, out _);
                    local = InSlew(part, work, seconds, phase, part.Local * Matrix4x4.Rotate(Quaternion.Euler(-(float)boom, 0f, 0f)));
                    return true;
                }
                case CranePart.Trolley:
                {
                    // Not turned with the boom: the boom is level whenever the trolley is out on it, and the trolley parks on the fixed backreach before it rises.
                    CraneMotion.ContainerCrane(work, seconds, phase, out _, out double trolley);
                    local = part.Local * Matrix4x4.Translate(new Vector3(0f, 0f, (float)(trolley - CraneMotion.TrolleyDrawnAt)));
                    return true;
                }
                case CranePart.Slew:
                {
                    CraneMotion.HarbourCrane(work, seconds, phase, out double slew, out _);
                    local = part.Local * Matrix4x4.Rotate(Quaternion.Euler(0f, (float)slew, 0f));
                    return true;
                }
                case CranePart.Jib:
                {
                    CraneMotion.HarbourCrane(work, seconds, phase, out _, out double jib);
                    local = InSlew(part, work, seconds, phase, part.Local * Matrix4x4.Rotate(Quaternion.Euler(-(float)(jib - CraneMotion.JibDrawnDegrees), 0f, 0f)));
                    return true;
                }
                default:
                    return false;
            }
        }

        /// <summary>A part inside a slew (its outer declared part) turned with it about the slew's origin.</summary>
        static Matrix4x4 InSlew(in AssetModel.Part part, float work, double seconds, double phase, in Matrix4x4 own)
        {
            if (CraneMotion.PartOf(part.OuterNode) != CranePart.Slew) return own;
            CraneMotion.HarbourCrane(work, seconds, phase, out double slew, out _);
            Matrix4x4 pivot = part.OuterPivot;
            return pivot * Matrix4x4.Rotate(Quaternion.Euler(0f, (float)slew, 0f)) * pivot.inverse * own;
        }

        /// <summary>The crane's work at (x, z), eased towards <paramref name="target"/> once per movement-clock moment; a new crane, or a jump of the clock, starts there at once.</summary>
        static float WorkNow(float x, float z, float target, double seconds)
        {
            long key = ((long)Mathf.RoundToInt(x * 2f) << 32) ^ (uint)Mathf.RoundToInt(z * 2f);
            if (s_Work.TryGetValue(key, out (float work, double seconds) last))
            {
                if (seconds == last.seconds) return last.work;
                double dt = seconds - last.seconds;
                float work = dt < 0 || dt > 30 ? target : CraneMotion.Ease(last.work, target, dt);
                s_Work[key] = (work, seconds);
                return work;
            }

            if (s_Work.Count >= MaxCranes) s_Work.Clear();
            s_Work[key] = (target, seconds);
            return target;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Source = null;
            s_Work.Clear();
        }
    }
}
