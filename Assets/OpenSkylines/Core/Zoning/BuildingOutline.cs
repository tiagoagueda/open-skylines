using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// One point of a building's real outline (issue #263), on the building's
    /// entity when its footprint is not a rectangle: the rings of a
    /// <see cref="FootprintOutline"/> one after another, each point naming its
    /// ring. The building's <see cref="Building.Footprint"/> is then the
    /// outline's bounding rectangle and its floor areas come from the
    /// outline's area. Saved with the building (zoning.buildings, version 4).
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct FootprintPoint : IBufferElementData
    {
        public float2 Position;

        /// <summary>Which ring the point belongs to, from 0.</summary>
        public ushort Ring;

        /// <summary>Whether that ring is a courtyard (a hole), not an outer ring.</summary>
        public bool Hole;
    }

    /// <summary>Puts a <see cref="FootprintOutline"/> on a building's entity and reads it back.</summary>
    public static class BuildingOutlines
    {
        /// <summary>Gives a building entity its outline (replacing any); does nothing for null.</summary>
        public static void Attach(EntityManager em, Entity e, FootprintOutline outline)
        {
            if (outline == null) return;
            DynamicBuffer<FootprintPoint> buffer = em.HasBuffer<FootprintPoint>(e) ? em.GetBuffer<FootprintPoint>(e) : em.AddBuffer<FootprintPoint>(e);
            Fill(buffer, outline);
        }

        public static void Fill(DynamicBuffer<FootprintPoint> buffer, FootprintOutline outline)
        {
            buffer.Clear();
            for (int r = 0; r < outline.RingCount; r++)
            {
                float[] ring = outline.Ring(r);
                bool hole = outline.IsHole(r);
                for (int i = 0; i + 1 < ring.Length; i += 2)
                {
                    buffer.Add(new FootprintPoint { Position = new float2(ring[i], ring[i + 1]), Ring = (ushort)r, Hole = hole });
                }
            }
        }

        /// <summary>The outline of a building entity, or null when it is a plain rectangle.</summary>
        public static FootprintOutline Of(EntityManager em, Entity e)
        {
            if (!em.HasBuffer<FootprintPoint>(e)) return null;
            DynamicBuffer<FootprintPoint> buffer = em.GetBuffer<FootprintPoint>(e, true);
            var points = new FootprintPoint[buffer.Length];
            for (int i = 0; i < points.Length; i++) points[i] = buffer[i];
            return FromPoints(points);
        }

        /// <summary>An outline from its points in ring order (as the buffer and the save keep them); null when there are none.</summary>
        public static FootprintOutline FromPoints(IReadOnlyList<FootprintPoint> points)
        {
            if (points == null || points.Count < 3) return null;
            var rings = new List<float[]>();
            var holes = new List<bool>();
            int start = 0;
            for (int i = 1; i <= points.Count; i++)
            {
                if (i < points.Count && points[i].Ring == points[start].Ring) continue;
                var ring = new float[(i - start) * 2];
                for (int k = start; k < i; k++)
                {
                    ring[2 * (k - start)] = points[k].Position.x;
                    ring[2 * (k - start) + 1] = points[k].Position.y;
                }

                rings.Add(ring);
                holes.Add(points[start].Hole);
                start = i;
            }

            return FootprintOutline.FromCleanRings(rings, holes);
        }

        /// <summary>
        /// The smallest rectangle around an outline (rotating over its outer
        /// rings' points), with Forward along its shorter side, pointing the
        /// way <paramref name="preferForward"/> does; false for a degenerate one.
        /// </summary>
        public static bool Bounds(FootprintOutline outline, float2 preferForward, out Rect2 rect)
        {
            rect = default;
            if (outline == null) return false;
            float bestArea = float.MaxValue;
            for (int r = 0; r < outline.RingCount; r++)
            {
                if (outline.IsHole(r)) continue;
                float[] ring = outline.Ring(r);
                int n = ring.Length / 2;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    float2 edge = new float2(ring[2 * j] - ring[2 * i], ring[2 * j + 1] - ring[2 * i + 1]);
                    if (math.lengthsq(edge) < 1e-6f) continue;
                    float2 u = math.normalize(edge), v = new float2(-u.y, u.x);
                    outline.Extent(u.x, u.y, out float minU, out float maxU);
                    outline.Extent(v.x, v.y, out float minV, out float maxV);
                    float area = (maxU - minU) * (maxV - minV);
                    if (area >= bestArea - 1e-4f) continue;
                    bestArea = area;
                    float2 centre = u * (minU + maxU) * 0.5f + v * (minV + maxV) * 0.5f;
                    float su = (maxU - minU) * 0.5f, sv = (maxV - minV) * 0.5f;
                    rect = sv <= su ? new Rect2(centre, v, new float2(su, sv)) : new Rect2(centre, u, new float2(sv, su));
                }
            }

            if (bestArea <= 1e-4f || bestArea == float.MaxValue) return false;
            if (math.dot(rect.Forward, preferForward) < 0f) rect.Forward = -rect.Forward;
            return true;
        }
    }
}
