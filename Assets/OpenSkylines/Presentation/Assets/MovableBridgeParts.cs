using System.Collections.Generic;
using OpenSkylines.Core.Assets;
using OpenSkylines.Core.Roads.Bridges;
using UnityEngine;

namespace OpenSkylines.Presentation.Assets
{
    /// <summary>
    /// The moving parts of movable bridge assets (#39), declared with the
    /// <c>bridge</c> driver (<c>parts = ["bascule+z:bridge", "bascule-z:bridge"]</c>)
    /// and moved by how open the bridge the model stands for is. The part's node
    /// sits on its pivot:
    /// <list type="bullet">
    /// <item><c>bascule+z</c>, <c>bascule-z</c>: a leaf reaching from its hinge
    /// towards +Z or -Z (glTF), tipping up about X by the bridge's leaf angle.</item>
    /// <item><c>swingspan</c>: turns about Y by the bridge's turn.</item>
    /// <item><c>liftspan</c>: rises along Y by the bridge's rise.</item>
    /// </list>
    /// A model knows nothing of the simulation, so the bridge is found by where
    /// the instance stands: the nearest movable bridge to its origin
    /// (<see cref="Publish"/>, refreshed each frame by <c>MovableBridgePresenter</c>
    /// from the simulation's <see cref="MovableBridges"/>). Presentation only.
    /// </summary>
    public static class MovableBridgeParts
    {
        /// <summary>A bridge further than this from a model's origin is not that model's.</summary>
        public const float Reach = 200f;

        static readonly List<(float x, float z, float motion)> s_Bridges = new List<(float, float, float)>();

        /// <summary>The bridges as they stand this frame: where each one's movable span is and how far it has moved (degrees or metres).</summary>
        public static void Publish(MovableBridges bridges)
        {
            s_Bridges.Clear();
            if (bridges == null) return;
            foreach (MovableBridge b in bridges.All)
            {
                s_Bridges.Add((b.Site.X, b.Site.Z, b.MotionNow));
            }
        }

        /// <summary>How far the bridge nearest a point has moved; 0 when none is near.</summary>
        public static float MotionNear(Vector3 at)
        {
            float best = Reach * Reach, motion = 0f;
            foreach ((float x, float z, float m) in s_Bridges)
            {
                float dx = x - at.x, dz = z - at.z, d = dx * dx + dz * dz;
                if (d <= best)
                {
                    best = d;
                    motion = m;
                }
            }

            return motion;
        }

        /// <summary>A bridge part's own transform about its node's origin, for the instance standing at <paramref name="world"/>.</summary>
        public static Matrix4x4 Move(in AssetModel.Part part, in Matrix4x4 world)
        {
            float motion = MotionNear(world.GetColumn(3));
            if (motion == 0f) return Matrix4x4.identity;
            string node = part.Node ?? string.Empty;
            // Unity's positive turn about X takes +Z down: a +Z leaf rises the other way.
            if (AssetAnimation.NodeMatches(node, "bascule+z")) return Matrix4x4.Rotate(Quaternion.Euler(-motion, 0f, 0f));
            if (AssetAnimation.NodeMatches(node, "bascule-z")) return Matrix4x4.Rotate(Quaternion.Euler(motion, 0f, 0f));
            if (AssetAnimation.NodeMatches(node, "swingspan")) return Matrix4x4.Rotate(Quaternion.Euler(0f, motion, 0f));
            if (AssetAnimation.NodeMatches(node, "liftspan")) return Matrix4x4.Translate(new Vector3(0f, motion, 0f));
            return Matrix4x4.identity;
        }
    }
}
