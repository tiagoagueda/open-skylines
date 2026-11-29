using System.Collections.Generic;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Utilities
{
    /// <summary>
    /// Builds the utility views: ribbons that follow the ground at a height
    /// (lines, cables, pipes), boxes (facilities, poles) and discs (consumers),
    /// sorted into colour buckets, one sub-mesh each.
    /// </summary>
    public sealed class UtilityMeshBuilder
    {
        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles;

        public UtilityMeshBuilder(int buckets)
        {
            m_Triangles = new List<int>[buckets];
            for (int i = 0; i < buckets; i++)
            {
                m_Triangles[i] = new List<int>();
            }
        }

        public int Buckets => m_Triangles.Length;

        public void Clear()
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> t in m_Triangles)
            {
                t.Clear();
            }
        }

        public void ToMesh(Mesh mesh)
        {
            mesh.Clear();
            mesh.indexFormat = m_Vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.subMeshCount = m_Triangles.Length;
            for (int i = 0; i < m_Triangles.Length; i++)
            {
                mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }

            mesh.RecalculateBounds();
        }

        static float Ground(float2 xz) => MapSession.GroundHeight(xz.x, xz.y);

        /// <summary>A flat ribbon from a to b, <paramref name="height"/> metres above the ground all along.</summary>
        public void AddRibbon(int bucket, float3 a, float3 b, float halfWidth, float height)
        {
            float2 d = b.xz - a.xz;
            float length = math.length(d);
            if (length < 0.01f)
            {
                return;
            }

            float2 dir = d / length;
            float2 right = new float2(dir.y, -dir.x) * halfWidth;
            int steps = math.clamp((int)math.ceil(length / 8f), 1, 512);
            for (int i = 0; i < steps; i++)
            {
                float2 p0 = a.xz + d * (i / (float)steps);
                float2 p1 = a.xz + d * ((i + 1) / (float)steps);
                float y0 = Ground(p0) + height, y1 = Ground(p1) + height;
                Quad(bucket,
                    new Vector3(p0.x - right.x, y0, p0.y - right.y),
                    new Vector3(p1.x - right.x, y1, p1.y - right.y),
                    new Vector3(p1.x + right.x, y1, p1.y + right.y),
                    new Vector3(p0.x + right.x, y0, p0.y + right.y),
                    Vector3.up);
            }
        }

        /// <summary>
        /// A straight span from <paramref name="a"/> to <paramref name="b"/> in
        /// the air (an overhead wire between two poles): it does not follow the
        /// ground. A flat band, plus an upright one when <paramref name="crossed"/>,
        /// so a thin wire shows from the side as well as from above.
        /// </summary>
        public void AddSpan(int bucket, float3 a, float3 b, float halfWidth, bool crossed)
        {
            float3 d = b - a;
            float2 flat = d.xz;
            if (math.lengthsq(flat) < 1e-4f)
            {
                return;
            }

            float2 dir = math.normalize(flat);
            var right = new Vector3(dir.y, 0f, -dir.x) * halfWidth;
            Vector3 p0 = a, p1 = b;
            Quad(bucket, p0 - right, p1 - right, p1 + right, p0 + right, Vector3.up);
            if (crossed)
            {
                var up = new Vector3(0f, halfWidth, 0f);
                Quad(bucket, p0 - up, p1 - up, p1 + up, p0 + up, right.normalized);
            }
        }

        /// <summary>How a point of an <see cref="AddExtrusion"/> profile takes its height.</summary>
        public enum ProfileHeight : byte
        {
            /// <summary>Its height above the ground there.</summary>
            Ground,

            /// <summary>At the crest given, but never less than its height above the ground.</summary>
            Crest,

            /// <summary>At the foot given (a quay's bed, a retaining wall's low side), metres.</summary>
            Foot,
        }

        /// <summary>
        /// A cross-section swept from <paramref name="a"/> to <paramref name="b"/>
        /// over the ground (#569: walls, levees, quays, pipes): each point of
        /// <paramref name="profile"/> is an offset across the line (right of it,
        /// seen from a) and a height taken as its <see cref="ProfileHeight"/>
        /// says; consecutive points make a face, lit square to it. Sampled
        /// every 8 m, so it follows the ground.
        /// </summary>
        public void AddExtrusion(int bucket, float3 a, float3 b, IReadOnlyList<(float across, float height, ProfileHeight mode)> profile,
            float crestY = 0f, float footY = 0f, float centreHeight = float.NaN)
        {
            float2 d = b.xz - a.xz;
            float length = math.length(d);
            if (length < 0.01f || profile == null || profile.Count < 2)
            {
                return;
            }

            float2 dir = d / length;
            float2 right = new float2(dir.y, -dir.x);
            int steps = math.clamp((int)math.ceil(length / 8f), 1, 512);
            Vector3 Point(float2 at, float ground, int k)
            {
                (float across, float height, ProfileHeight mode) = profile[k];
                float y = mode == ProfileHeight.Crest ? math.max(crestY, ground + height) : mode == ProfileHeight.Foot ? footY : ground + height;
                float2 p = at + right * across;
                return new Vector3(p.x, y, p.y);
            }

            for (int i = 0; i < steps; i++)
            {
                float2 p0 = a.xz + d * (i / (float)steps);
                float2 p1 = a.xz + d * ((i + 1) / (float)steps);
                float g0 = Ground(p0), g1 = Ground(p1);
                for (int k = 0; k + 1 < profile.Count; k++)
                {
                    Vector3 a0 = Point(p0, g0, k), b0 = Point(p0, g0, k + 1), a1 = Point(p1, g1, k), b1 = Point(p1, g1, k + 1);
                    // The face's outward normal: square to its edge in the cross-section, away from the profile's middle.
                    float du = profile[k + 1].across - profile[k].across, dy = b0.y - a0.y;
                    var normal = new Vector3(right.x * dy, -du, right.y * dy);
                    float mid = (profile[k].across + profile[k + 1].across) * 0.5f;
                    if (normal.sqrMagnitude < 1e-8f) normal = Vector3.up;
                    // Faces of a closed profile point away from its middle; the top of a wall points up.
                    // A closed profile round a centre (a pipe, centreHeight above the ground) points away from it.
                    float up = float.IsNaN(centreHeight) ? 1f : (a0.y + b0.y) * 0.5f - (g0 + centreHeight);
                    var outward = new Vector3(right.x * mid, up, right.y * mid);
                    if (Vector3.Dot(normal, outward) < 0f) normal = -normal;
                    Quad(bucket, a0, b0, b1, a1, normal.normalized);
                }
            }
        }

        /// <summary>A box standing on the ground: <paramref name="size"/> is width (x), height and depth (z) before the yaw.</summary>
        public void AddBox(int bucket, float3 centre, float yaw, float3 size) => AddBoxAt(bucket, centre, Ground(centre.xz), yaw, size);

        /// <summary>A box whose base is at height <paramref name="baseY"/> (a mast on a bridge deck stands on the deck, not the ground).</summary>
        public void AddBoxAt(int bucket, float3 centre, float baseY, float yaw, float3 size)
        {
            float ground = baseY;
            quaternion q = quaternion.RotateY(yaw);
            float3 h = size * 0.5f;
            Vector3 P(float x, float y, float z)
            {
                float3 local = math.mul(q, new float3(x * h.x, 0f, z * h.z));
                return new Vector3(centre.x + local.x, ground + y * size.y, centre.z + local.z);
            }

            Vector3 N(float x, float z) => (Vector3)math.mul(q, new float3(x, 0f, z));

            Quad(bucket, P(-1, 1, -1), P(-1, 1, 1), P(1, 1, 1), P(1, 1, -1), Vector3.up);
            Quad(bucket, P(-1, 0, -1), P(-1, 1, -1), P(1, 1, -1), P(1, 0, -1), N(0, -1));
            Quad(bucket, P(1, 0, 1), P(1, 1, 1), P(-1, 1, 1), P(-1, 0, 1), N(0, 1));
            Quad(bucket, P(-1, 0, 1), P(-1, 1, 1), P(-1, 1, -1), P(-1, 0, -1), N(-1, 0));
            Quad(bucket, P(1, 0, -1), P(1, 1, -1), P(1, 1, 1), P(1, 0, 1), N(1, 0));
        }

        /// <summary>A ring on the ground (it follows the hills) at a radius around a point: a reach or catchment preview.</summary>
        public void AddRing(int bucket, float2 centre, float radius, float halfWidth, float height = 0.5f)
        {
            if (radius <= 1f) return;
            int sides = math.clamp((int)(radius / 25f), 12, 160);
            for (int i = 0; i < sides; i++)
            {
                math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                AddRibbon(bucket, new float3(centre.x + s0 * radius, 0f, centre.y + c0 * radius),
                    new float3(centre.x + s1 * radius, 0f, centre.y + c1 * radius), halfWidth, height);
            }
        }

        /// <summary>A flat disc a little above the ground.</summary>
        public void AddDisc(int bucket, float3 centre, float radius, float height)
        {
            const int sides = 16;
            float y = Ground(centre.xz) + height;
            var c = new Vector3(centre.x, y, centre.z);
            for (int i = 0; i < sides; i++)
            {
                math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                Triangle(bucket, c, new Vector3(centre.x + c1 * radius, y, centre.z + s1 * radius), new Vector3(centre.x + c0 * radius, y, centre.z + s0 * radius), Vector3.up);
            }
        }

        /// <summary>A quad, wound so its front face points along <paramref name="normal"/>.</summary>
        void Quad(int bucket, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 normal)
        {
            Triangle(bucket, p0, p1, p2, normal);
            Triangle(bucket, p0, p2, p3, normal);
        }

        void Triangle(int bucket, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 normal)
        {
            // Unity's front faces wind clockwise seen from the front: cross(p1-p0, p2-p0) points out.
            if (Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), normal) < 0f)
            {
                (p1, p2) = (p2, p1);
            }

            int i = m_Vertices.Count;
            m_Vertices.Add(p0);
            m_Vertices.Add(p1);
            m_Vertices.Add(p2);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            List<int> t = m_Triangles[bucket];
            t.Add(i);
            t.Add(i + 1);
            t.Add(i + 2);
        }
    }
}
