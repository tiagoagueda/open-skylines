using System.Collections.Generic;
using UnityEngine;

namespace OpenSkylines.Presentation.Rendering
{
    /// <summary>
    /// The world bounds of a batch of instances, for <see cref="RenderParams.worldBounds"/>.
    /// Unity culls an instanced draw as one, by those bounds: left unset, they do
    /// not cover where the instances are, and the whole batch vanishes when the
    /// camera comes close. Each instance counts as a sphere round its position
    /// that holds the mesh at the instance's largest scale.
    /// </summary>
    public static class InstanceBounds
    {
        public static Bounds Of(Mesh mesh, Matrix4x4[] matrices, int start, int count)
        {
            Bounds local = mesh.bounds;
            float radius = local.center.magnitude + local.extents.magnitude;
            var bounds = new Bounds();
            for (int i = start; i < start + count; i++)
            {
                Add(ref bounds, matrices[i], radius, i == start);
            }

            return bounds;
        }

        public static Bounds Of(Mesh mesh, List<Matrix4x4> matrices, int start, int count)
        {
            Bounds local = mesh.bounds;
            float radius = local.center.magnitude + local.extents.magnitude;
            var bounds = new Bounds();
            for (int i = start; i < start + count; i++)
            {
                Add(ref bounds, matrices[i], radius, i == start);
            }

            return bounds;
        }

        static void Add(ref Bounds bounds, in Matrix4x4 m, float radius, bool first)
        {
            float scale = Mathf.Max(((Vector3)m.GetColumn(0)).magnitude, Mathf.Max(((Vector3)m.GetColumn(1)).magnitude, ((Vector3)m.GetColumn(2)).magnitude));
            var sphere = new Bounds(m.GetColumn(3), Vector3.one * (2f * radius * scale));
            if (first) bounds = sphere;
            else bounds.Encapsulate(sphere);
        }
    }
}
