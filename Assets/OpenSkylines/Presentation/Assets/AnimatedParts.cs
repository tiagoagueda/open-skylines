using System;
using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// The runtime hook for an asset's declared moving parts ([animation]
    /// parts in asset.toml, <see cref="AssetAnimation"/>): a part's driver
    /// gives a value, 0 to 1, from <see cref="ModelPose.Drivers"/>, and this
    /// turns it into the part's motion about its node's origin.
    ///
    /// <para>Built in: parts whose node name already moves
    /// (<see cref="ModelMotion"/>) take the value as how open or how active
    /// they are: <c>door+y</c>, <c>door+z</c>, <c>door-z</c> slide open by it,
    /// gates swing open by it, swings and roundabouts run while it is above
    /// 0, sails turn with the movement clock, and a beam pump's beam and
    /// cranks nod and turn while it is above 0, each pump at its own phase. Any other name (a vane, a
    /// shutter, a crane's boom) stays still until a view registers how it
    /// moves with <see cref="Register"/>: each living effect (wind, opening
    /// hours, cranes...) brings its own mover, this class only routes the
    /// value. Presentation only: the value comes from simulation state.</para>
    /// </summary>
    public static class AnimatedParts
    {
        /// <summary>
        /// Moves one part: the driver's value (0 to 1), the movement clock's
        /// seconds (for a phase) and the part's size along its motion (its
        /// mesh's height for a part with no built-in motion), giving the
        /// part's own transform about its node's origin.
        /// </summary>
        public delegate Matrix4x4 Mover(float value, double seconds, float amount);

        static readonly List<(string node, Mover mover)> s_Movers = new List<(string, Mover)>();

        /// <summary>
        /// How parts named <paramref name="node"/> (and <c>node.001</c>,
        /// <c>node_left</c>...) move from their driver's value. A later
        /// registration for the same name replaces the earlier one.
        /// </summary>
        public static void Register(string node, Mover mover)
        {
            if (string.IsNullOrEmpty(node) || mover == null) throw new ArgumentException("a part name and a mover");
            s_Movers.RemoveAll(m => string.Equals(m.node, node, StringComparison.OrdinalIgnoreCase));
            s_Movers.Add((node, mover));
        }

        /// <summary>Forgets every registered mover (tests, a new game).</summary>
        public static void ClearMovers() => s_Movers.Clear();

        /// <summary>Finds the mover registered for a node, if any.</summary>
        public static bool TryGetMover(string nodeName, out Mover mover)
        {
            foreach ((string node, Mover m) in s_Movers)
            {
                if (AssetAnimation.NodeMatches(nodeName, node))
                {
                    mover = m;
                    return true;
                }
            }

            mover = null;
            return false;
        }

        /// <summary>A driven part's transform about its node's origin, for this instance's pose.</summary>
        public static Matrix4x4 Move(in AssetModel.Part part, in ModelPose pose)
        {
            float value = pose.Drivers.Value(part.Driver);
            double seconds = pose.Drivers.Seconds;
            if (TryGetMover(part.Node, out Mover mover)) return mover(value, seconds, part.Amount);
            switch (part.Motion)
            {
                case PartMotion.DoorPlusZ:
                    return Matrix4x4.Translate(new Vector3(0f, 0f, part.Amount * value));
                case PartMotion.DoorMinusZ:
                    return Matrix4x4.Translate(new Vector3(0f, 0f, -part.Amount * value));
                case PartMotion.DoorPlusY:
                    return Matrix4x4.Translate(new Vector3(0f, part.Amount * value, 0f));
                case PartMotion.Swing:
                    return Matrix4x4.Rotate(Quaternion.Euler(ModelMotion.TurnDegrees(part.Motion, seconds, value), 0f, 0f));
                case PartMotion.Spin:
                case PartMotion.GateLeft:
                case PartMotion.GateRight:
                    return Matrix4x4.Rotate(Quaternion.Euler(0f, ModelMotion.TurnDegrees(part.Motion, seconds, value), 0f));
                case PartMotion.Rotor:
                    return value > 0f ? Matrix4x4.Rotate(Quaternion.Euler(0f, 0f, ModelMotion.TurnDegrees(part.Motion, seconds, value))) : Matrix4x4.identity;
                case PartMotion.BeamPump:
                case PartMotion.PumpCrank:
                    // Each pump of a model at its own phase, from where its nodes stand across it; at rest (value 0) level.
                    return Matrix4x4.Rotate(Quaternion.Euler(value > 0f
                        ? ModelMotion.PumpDegrees(part.Motion, seconds, ModelMotion.PumpPhase(part.Local.m03))
                        : ModelMotion.PumpDegrees(part.Motion, 0), 0f, 0f));
                default:
                    return Matrix4x4.identity;
            }
        }

        /// <summary>
        /// Where an [animation-points] point of a model standing at
        /// <paramref name="world"/> is, for an effect to emit from: glTF is
        /// right-handed and the importer negates X, so the point does too
        /// (as for [lights]).
        /// </summary>
        public static Vector3 PointToWorld(in Matrix4x4 world, in AnimationPoint point) =>
            world.MultiplyPoint3x4(new Vector3(-(float)point.X, (float)point.Y, (float)point.Z));

        /// <summary>
        /// The effects of an asset to draw at this pose, each with where it
        /// comes from and how strong it is (its driver's value, 0 to 1); effects
        /// whose point is missing or whose value is 0 are left out. For the
        /// views of smoke, steam and fountains to call.
        /// </summary>
        public static void Effects(AssetDefinition asset, in Matrix4x4 world, in ModelPose pose, List<(AnimationEffect effect, Vector3 at, float value)> into)
        {
            AssetAnimation anim = asset?.Animation;
            if (anim == null) return;
            foreach (AnimationEffect e in anim.Living)
            {
                float value = pose.Drivers.Value(e.Driver);
                if (value <= 0f || !anim.TryGetPoint(e.Point, out AnimationPoint p)) continue;
                into.Add((e, PointToWorld(world, p), value));
            }
        }
    }
}
