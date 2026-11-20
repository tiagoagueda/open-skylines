using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using OpenSkylines.Core.Roads.Lanes;
using OpenSkylines.Core.Terrain;
using Unity.Mathematics;
using UnityEngine;

namespace OpenSkylines.Presentation.Roads
{
    /// <summary>
    /// Builds road meshes from road data. Three sub-meshes, one per material:
    /// 0 asphalt, 1 pavement and kerbs, 2 road markings.
    ///
    /// Shapes are built at ground level with heights as offsets; every vertex is
    /// then lifted onto the open map's terrain, so roads drape over hills. Until
    /// roads grade the ground under them, the offsets are generous enough that
    /// the terrain does not poke through on gentle slopes.
    /// </summary>
    public sealed class RoadMeshBuilder
    {
        public const int AsphaltSubMesh = 0;
        public const int PavementSubMesh = 1;
        public const int MarkingSubMesh = 2;

        public const float AsphaltY = 0.25f;
        public const float PavementY = 0.4f;
        const float MarkingY = AsphaltY + 0.01f;
        const float MarkingHalfWidth = 0.08f;
        const float DashLength = 3f;
        const float DashGap = 6f;

        readonly List<Vector3> m_Vertices = new List<Vector3>();
        readonly List<Vector3> m_Normals = new List<Vector3>();
        readonly List<int>[] m_Triangles = { new List<int>(), new List<int>(), new List<int>() };

        public void Clear()
        {
            m_Vertices.Clear();
            m_Normals.Clear();
            foreach (List<int> list in m_Triangles)
            {
                list.Clear();
            }
        }

        public void ToMesh(Mesh mesh)
        {
            mesh.Clear();
            mesh.indexFormat = m_Vertices.Count > 65000
                ? UnityEngine.Rendering.IndexFormat.UInt32
                : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.SetVertices(m_Vertices);
            mesh.SetNormals(m_Normals);
            mesh.subMeshCount = m_Triangles.Length;
            for (int i = 0; i < m_Triangles.Length; i++)
            {
                mesh.SetTriangles(m_Triangles[i], i, calculateBounds: false);
            }

            mesh.RecalculateBounds();
        }

        // ------------------------------------------------------------------ segments

        /// <summary>A road strip of the original 12 m road along a centre line, between its junction trims.</summary>
        public void AddSegment(in Bezier3 centre, float length) =>
            AddSegment(centre, length, RoadPresets.Get(RoadPresets.LocalStreet));

        /// <summary>
        /// A road along a centre line, between its junction trims, strip by strip
        /// from its cross-section: carriageway strips at asphalt height, sidewalks,
        /// verges and medians raised behind kerbs, dashed lines between traffic lanes.
        /// </summary>
        public void AddSegment(in Bezier3 centre, float length, CrossSection section)
        {
            int lanes = section.Lanes.Count;
            var edges = new float2[lanes];
            var raised = new bool[lanes];
            for (int k = 0; k < lanes; k++)
            {
                edges[k] = section.LaneEdges(k);
                raised[k] = IsRaised(section.Lanes[k].Type);
            }

            int steps = math.max(1, (int)math.ceil(length / 3f));
            float3 previousP = default, previousR = default;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                float3 p = centre.Position(t);
                p.y = 0f;
                float3 r = centre.Right(t);
                if (i > 0)
                {
                    for (int k = 0; k < lanes; k++)
                    {
                        AddLaneSlice(previousP, previousR, p, r, edges[k], raised[k],
                            k > 0 && raised[k - 1], k < lanes - 1 && raised[k + 1], k == 0, k == lanes - 1);
                    }
                }

                previousP = p;
                previousR = r;
            }

            // Dashed lines between neighbouring traffic lanes, measured along the curve
            // (t is close enough to arc length for road curves).
            for (int k = 1; k < lanes; k++)
            {
                if (!section.Lanes[k - 1].Type.IsForMovingVehicles() || !section.Lanes[k].Type.IsForMovingVehicles())
                {
                    continue;
                }

                float offset = edges[k].x;
                for (float d = DashGap * 0.5f; d + DashLength <= length; d += DashLength + DashGap)
                {
                    AddMarking(centre, d / length, (d + DashLength) / length, offset);
                }
            }
        }

        /// <summary>Strips that sit on a kerb above the carriageway.</summary>
        static bool IsRaised(LaneType type) =>
            type == LaneType.Sidewalk || type == LaneType.Planting || type == LaneType.Median || type == LaneType.Buffer;

        /// <summary>One slice of one strip between two cross sections, with kerbs where it meets lower strips.</summary>
        void AddLaneSlice(float3 p0, float3 r0, float3 p1, float3 r1, float2 edge, bool raised,
            bool leftRaised, bool rightRaised, bool outerLeft, bool outerRight)
        {
            float y = raised ? PavementY : AsphaltY;
            int subMesh = raised ? PavementSubMesh : AsphaltSubMesh;
            AddQuadUp(subMesh,
                p0 + r0 * edge.x + Up(y), p0 + r0 * edge.y + Up(y),
                p1 + r1 * edge.y + Up(y), p1 + r1 * edge.x + Up(y));

            float3 right = (r0 + r1) * 0.5f;
            if (raised)
            {
                // Kerbs facing a lower strip beside it, and the outer edges down to the ground.
                if (!leftRaised)
                {
                    AddWall(p0 + r0 * edge.x, p1 + r1 * edge.x, -right, outerLeft ? 0f : AsphaltY);
                }

                if (!rightRaised)
                {
                    AddWall(p0 + r0 * edge.y, p1 + r1 * edge.y, right, outerRight ? 0f : AsphaltY);
                }
            }
            else
            {
                // A road with no sidewalk: the edge of the asphalt down to the ground.
                if (outerLeft)
                {
                    AddWall(p0 + r0 * edge.x, p1 + r1 * edge.x, -right, 0f, AsphaltY);
                }

                if (outerRight)
                {
                    AddWall(p0 + r0 * edge.y, p1 + r1 * edge.y, right, 0f, AsphaltY);
                }
            }
        }

        void AddMarking(in Bezier3 centre, float t0, float t1, float offset = 0f)
        {
            float3 p0 = centre.Position(t0) + centre.Right(t0) * offset;
            float3 p1 = centre.Position(t1) + centre.Right(t1) * offset;
            float3 r0 = centre.Right(t0) * MarkingHalfWidth;
            float3 r1 = centre.Right(t1) * MarkingHalfWidth;
            p0.y = p1.y = MarkingY;
            AddQuadUp(MarkingSubMesh, p0 - r0, p0 + r0, p1 + r1, p1 - r1);
        }

        // ------------------------------------------------------------------ junctions

        /// <summary>One road arriving at a junction, as the junction mesh needs it.</summary>
        public struct JunctionArm
        {
            /// <summary>Point on the centre line where the segment's own mesh stops.</summary>
            public float3 End;

            /// <summary>Unit direction from the junction out along the segment.</summary>
            public float3 Direction;

            /// <summary>
            /// Edges of the carriageway and of the whole road, as offsets to the right of
            /// <see cref="Direction"/>; zero for the original 12 m road.
            /// </summary>
            public float2 Carriageway;
            public float2 Outer;
        }

        /// <summary>
        /// Fills the space between trimmed segment ends: an asphalt polygon in the
        /// middle and pavement corners between neighbouring arms.
        /// </summary>
        public void AddJunction(float3 centre, List<JunctionArm> arms)
        {
            if (arms.Count < 2)
            {
                return;
            }

            arms.Sort((x, y) => math.atan2(x.Direction.z, x.Direction.x).CompareTo(math.atan2(y.Direction.z, y.Direction.x)));

            centre.y = 0f;
            for (int i = 0; i < arms.Count; i++)
            {
                JunctionArm arm = arms[i];
                if (math.all(arm.Outer == float2.zero))
                {
                    arm.Carriageway = new float2(-RoadSpec.AsphaltHalfWidth, RoadSpec.AsphaltHalfWidth);
                    arm.Outer = new float2(-RoadSpec.HalfWidth, RoadSpec.HalfWidth);
                    arms[i] = arm;
                }
            }

            // Corners in counter-clockwise order: for an arm pointing away from the
            // junction, its right side comes first going counter-clockwise.
            var ring = new List<float3>(arms.Count * 2);
            foreach (JunctionArm arm in arms)
            {
                float3 r = Bezier3.RightOf(arm.Direction);
                ring.Add(Flat(arm.End) + r * arm.Carriageway.y);
                ring.Add(Flat(arm.End) + r * arm.Carriageway.x);
            }

            for (int i = 0; i < ring.Count; i++)
            {
                AddTriangleUp(AsphaltSubMesh,
                    centre + Up(AsphaltY), ring[i] + Up(AsphaltY), ring[(i + 1) % ring.Count] + Up(AsphaltY));
            }

            // Pavement corners: from the left side of one arm to the right side of the next.
            for (int i = 0; i < arms.Count; i++)
            {
                JunctionArm arm = arms[i];
                JunctionArm next = arms[(i + 1) % arms.Count];
                float3 r = Bezier3.RightOf(arm.Direction);
                float3 rn = Bezier3.RightOf(next.Direction);

                float3 innerA = Flat(arm.End) + r * arm.Carriageway.x;
                float3 outerA = Flat(arm.End) + r * arm.Outer.x;
                float3 innerB = Flat(next.End) + rn * next.Carriageway.y;
                float3 outerB = Flat(next.End) + rn * next.Outer.y;

                if (math.distancesq(innerA, outerA) < 0.01f && math.distancesq(innerB, outerB) < 0.01f)
                {
                    continue; // No sidewalks on either side: the asphalt fills the corner.
                }

                if (math.distancesq(innerA, innerB) < 0.01f && math.distancesq(outerA, outerB) < 0.01f)
                {
                    continue; // Straight continuation: nothing to fill.
                }

                AddQuadUp(PavementSubMesh,
                    innerA + Up(PavementY), outerA + Up(PavementY), outerB + Up(PavementY), innerB + Up(PavementY));

                float3 towardsRoad = centre - (innerA + innerB) * 0.5f;
                AddWall(innerA, innerB, towardsRoad);
            }
        }

        // ------------------------------------------------------------------ previews

        /// <summary>A flat strip the width of the road, for tool previews and highlights.</summary>
        public void AddFlatStrip(in Bezier3 centre, float length, float y, float halfWidth, int subMesh = AsphaltSubMesh)
        {
            int steps = math.max(1, (int)math.ceil(length / 3f));
            for (int i = 0; i < steps; i++)
            {
                float t0 = i / (float)steps;
                float t1 = (i + 1) / (float)steps;
                float3 p0 = Flat(centre.Position(t0));
                float3 p1 = Flat(centre.Position(t1));
                float3 r0 = centre.Right(t0) * halfWidth;
                float3 r1 = centre.Right(t1) * halfWidth;
                AddQuadUp(subMesh, p0 - r0 + Up(y), p0 + r0 + Up(y), p1 + r1 + Up(y), p1 - r1 + Up(y));
            }
        }

        /// <summary>A flat disc, for snap markers.</summary>
        public void AddDisc(float3 centre, float radius, float y, int subMesh = AsphaltSubMesh)
        {
            const int sides = 24;
            centre = Flat(centre) + Up(y);
            for (int i = 0; i < sides; i++)
            {
                math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                AddTriangleUp(subMesh, centre, centre + new float3(c0, 0f, s0) * radius, centre + new float3(c1, 0f, s1) * radius);
            }
        }

        /// <summary>A flat ring draped on the ground, for brush outlines.</summary>
        public void AddRing(float3 centre, float radius, float width, float y, int subMesh = AsphaltSubMesh)
        {
            int sides = math.clamp((int)(radius * 0.5f), 32, 128);
            centre = Flat(centre);
            float inner = math.max(0f, radius - width * 0.5f), outer = radius + width * 0.5f;
            for (int i = 0; i < sides; i++)
            {
                math.sincos(2f * math.PI * i / sides, out float s0, out float c0);
                math.sincos(2f * math.PI * (i + 1) / sides, out float s1, out float c1);
                float3 d0 = new float3(c0, 0f, s0), d1 = new float3(c1, 0f, s1);
                AddQuadUp(subMesh, centre + d0 * inner + Up(y), centre + d0 * outer + Up(y),
                    centre + d1 * outer + Up(y), centre + d1 * inner + Up(y));
            }
        }

        // ------------------------------------------------------------------ primitives

        static float3 Up(float y) => new float3(0f, y, 0f);
        static float3 Flat(float3 p) => new float3(p.x, 0f, p.z);

        /// <summary>Adds a triangle facing up, whatever order the points come in.</summary>
        void AddTriangleUp(int subMesh, float3 p0, float3 p1, float3 p2)
        {
            if (math.cross(p1 - p0, p2 - p0).y < 0f)
            {
                (p1, p2) = (p2, p1);
            }

            AddTriangle(subMesh, p0, p1, p2, new float3(0f, 1f, 0f));
        }

        void AddQuadUp(int subMesh, float3 p0, float3 p1, float3 p2, float3 p3)
        {
            AddTriangleUp(subMesh, p0, p1, p2);
            AddTriangleUp(subMesh, p0, p2, p3);
        }

        /// <summary>
        /// A vertical face between two ground points, from asphalt (or ground)
        /// height up to pavement height, facing <paramref name="facing"/>.
        /// </summary>
        void AddWall(float3 a, float3 b, float3 facing, float bottom = AsphaltY, float top = PavementY)
        {
            float3 normal = math.normalizesafe(new float3(facing.x, 0f, facing.z));
            float3 a0 = Flat(a) + Up(bottom), a1 = Flat(a) + Up(top);
            float3 b0 = Flat(b) + Up(bottom), b1 = Flat(b) + Up(top);

            // Unity's front faces wind clockwise, which makes cross(p1-p0, p2-p0) the outward normal.
            if (math.dot(math.cross(b0 - a0, a1 - a0), normal) < 0f)
            {
                (a0, b0) = (b0, a0);
                (a1, b1) = (b1, a1);
            }

            AddTriangle(PavementSubMesh, a0, b0, a1, normal);
            AddTriangle(PavementSubMesh, a1, b0, b1, normal);
        }

        void AddTriangle(int subMesh, float3 p0, float3 p1, float3 p2, float3 normal)
        {
            p0.y += MapSession.GroundHeight(p0.x, p0.z);
            p1.y += MapSession.GroundHeight(p1.x, p1.z);
            p2.y += MapSession.GroundHeight(p2.x, p2.z);

            int index = m_Vertices.Count;
            m_Vertices.Add(p0);
            m_Vertices.Add(p1);
            m_Vertices.Add(p2);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            m_Normals.Add(normal);
            List<int> triangles = m_Triangles[subMesh];
            triangles.Add(index);
            triangles.Add(index + 1);
            triangles.Add(index + 2);
        }
    }
}
