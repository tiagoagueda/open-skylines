using System;
using System.Collections.Generic;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>
    /// A building's real outline on the ground when it is not a rectangle
    /// (issue #263): one or more outer rings with any courtyards (holes), in
    /// map metres as x, z pairs. Outer rings turn counter-clockwise (positive
    /// shoelace area in x, z), holes clockwise, so the material is always on
    /// the left of an edge and the outside on its right. Made only through
    /// <see cref="FromRings"/> (cleans and checks the rings: no repeated
    /// closing point, no slivers or straight-line points, at most
    /// <see cref="MaxRingPoints"/> points a ring, no ring crossing itself or
    /// another, every hole inside an outer ring) or the generator's shapes,
    /// so the mesh builder and picking can trust it. Unity-free.
    /// </summary>
    public sealed class FootprintOutline
    {
        /// <summary>Most points a ring keeps; longer rings are simplified (the least noticeable point goes first).</summary>
        public const int MaxRingPoints = 64;

        /// <summary>Most rings an outline keeps (outer rings first, then the largest holes).</summary>
        public const int MaxRings = 16;

        /// <summary>Points closer than this to the one before are merged.</summary>
        public const float MinEdge = 0.25f;

        /// <summary>A point less than this off the line through its neighbours is dropped.</summary>
        public const float StraightTolerance = 0.08f;

        /// <summary>Rings (and holes) with less area are dropped, square metres.</summary>
        public const float MinRingArea = 2f;

        readonly List<float[]> m_Rings;
        readonly List<bool> m_Holes;

        FootprintOutline(List<float[]> rings, List<bool> holes)
        {
            m_Rings = rings;
            m_Holes = holes;
        }

        public int RingCount => m_Rings.Count;

        /// <summary>A ring's points as x, z pairs, without repeating the first.</summary>
        public float[] Ring(int index) => m_Rings[index];

        public bool IsHole(int index) => m_Holes[index];

        public int PointCount
        {
            get
            {
                int n = 0;
                foreach (float[] r in m_Rings) n += r.Length / 2;
                return n;
            }
        }

        /// <summary>Ground area, holes taken out, in square metres.</summary>
        public float Area
        {
            get
            {
                double a = 0;
                foreach (float[] r in m_Rings) a += SignedArea(r); // holes are negative
                return (float)a;
            }
        }

        /// <summary>Whether it has courtyards.</summary>
        public bool HasHoles => m_Holes.Contains(true);

        /// <summary>
        /// An outline from rings of x, z pairs (a closing point that repeats
        /// the first is fine); <paramref name="outerRings"/> of them, first,
        /// are outer rings, the rest holes. Cleaned and checked as the class
        /// says; holes that cross a ring or lie outside every outer ring are
        /// dropped, as are outer rings that cross themselves or another.
        /// Null when no outer ring is left.
        /// </summary>
        public static FootprintOutline FromRings(IReadOnlyList<float[]> rings, int outerRings)
        {
            if (rings == null) return null;
            var outers = new List<float[]>();
            var holes = new List<float[]>();
            for (int i = 0; i < rings.Count; i++)
            {
                float[] clean = Clean(rings[i]);
                if (clean == null) continue;
                double area = SignedArea(clean);
                bool hole = i >= outerRings;
                if (hole == area > 0) clean = Reverse(clean);
                (hole ? holes : outers).Add(clean);
            }

            // Outer rings must be simple and keep apart.
            var keptOuters = new List<float[]>();
            foreach (float[] o in outers)
            {
                if (SelfCrosses(o)) continue;
                bool clash = false;
                foreach (float[] k in keptOuters) clash |= RingsCross(o, k) || ContainsPoint(k, o[0], o[1]) || ContainsPoint(o, k[0], k[1]);
                if (!clash) keptOuters.Add(o);
                if (keptOuters.Count >= MaxRings) break;
            }

            if (keptOuters.Count == 0) return null;

            // Holes: simple, inside an outer ring, crossing nothing kept.
            holes.Sort((a, b) => Math.Abs(SignedArea(b)).CompareTo(Math.Abs(SignedArea(a))));
            var all = new List<float[]>(keptOuters);
            var flags = new List<bool>();
            foreach (float[] _ in keptOuters) flags.Add(false);
            foreach (float[] h in holes)
            {
                if (all.Count >= MaxRings) break;
                if (SelfCrosses(h)) continue;
                bool inside = false;
                foreach (float[] o in keptOuters) inside |= ContainsPoint(o, h[0], h[1]);
                if (!inside) continue;
                bool clash = false;
                foreach (float[] k in all) clash |= RingsCross(h, k);
                for (int k = keptOuters.Count; k < all.Count && !clash; k++) clash |= ContainsPoint(all[k], h[0], h[1]) || ContainsPoint(h, all[k][0], all[k][1]);
                if (clash) continue;
                all.Add(h);
                flags.Add(true);
            }

            // It must cut into triangles that cover it; if the holes get in the way, without them.
            var outline = new FootprintOutline(all, flags);
            if (outline.Covers()) return outline;
            outline = new FootprintOutline(keptOuters, keptOuters.ConvertAll(_ => false));
            return outline.Covers() ? outline : null;
        }

        /// <summary>Whether <see cref="Triangulate"/> covers the whole area.</summary>
        bool Covers()
        {
            List<int> t = Triangulate(out float[] p);
            double sum = 0;
            for (int i = 0; i + 2 < t.Count; i += 3)
            {
                sum += Cross(p[2 * t[i]], p[2 * t[i] + 1], p[2 * t[i + 1]], p[2 * t[i + 1] + 1], p[2 * t[i + 2]], p[2 * t[i + 2] + 1]) * 0.5;
            }

            double area = Area;
            return t.Count > 0 && Math.Abs(sum - area) <= 0.01 * area + 0.05;
        }

        /// <summary>An outline exactly as given (rings already clean and oriented): for the generator's shapes and saved outlines.</summary>
        public static FootprintOutline FromCleanRings(IReadOnlyList<float[]> rings, IReadOnlyList<bool> holes)
        {
            var r = new List<float[]>(rings.Count);
            var h = new List<bool>(rings.Count);
            for (int i = 0; i < rings.Count; i++)
            {
                if (rings[i] == null || rings[i].Length < 6) continue;
                r.Add(rings[i]);
                h.Add(holes[i]);
            }

            return r.Count == 0 || h.TrueForAll(x => x) ? null : new FootprintOutline(r, h);
        }

        /// <summary>Whether a point on the ground is inside (in an outer ring and in no hole).</summary>
        public bool Contains(float x, float z)
        {
            bool inside = false;
            for (int i = 0; i < m_Rings.Count; i++)
            {
                if (!m_Holes[i] && ContainsPoint(m_Rings[i], x, z)) inside = true;
            }

            if (!inside) return false;
            for (int i = 0; i < m_Rings.Count; i++)
            {
                if (m_Holes[i] && ContainsPoint(m_Rings[i], x, z)) return false;
            }

            return true;
        }

        /// <summary>The extent along an axis (a unit x, z direction): smallest and largest projection of any point.</summary>
        public void Extent(float axisX, float axisZ, out float min, out float max)
        {
            min = float.MaxValue;
            max = float.MinValue;
            foreach (float[] r in m_Rings)
            {
                for (int i = 0; i + 1 < r.Length; i += 2)
                {
                    float p = r[i] * axisX + r[i + 1] * axisZ;
                    if (p < min) min = p;
                    if (p > max) max = p;
                }
            }
        }

        /// <summary>
        /// Triangles covering the outline, holes left open: all ring points as
        /// x, z pairs in <paramref name="points"/>, and index triples into them,
        /// each counter-clockwise in x, z. Empty if a ring cannot be cut up
        /// (never for an outline made by <see cref="FromRings"/>).
        /// </summary>
        public List<int> Triangulate(out float[] points)
        {
            int total = PointCount;
            points = new float[total * 2];
            var starts = new int[m_Rings.Count];
            int at = 0;
            for (int i = 0; i < m_Rings.Count; i++)
            {
                starts[i] = at / 2;
                Array.Copy(m_Rings[i], 0, points, at, m_Rings[i].Length);
                at += m_Rings[i].Length;
            }

            var triangles = new List<int>();
            for (int o = 0; o < m_Rings.Count; o++)
            {
                if (m_Holes[o]) continue;
                var polygon = new List<int>();
                for (int k = 0; k < m_Rings[o].Length / 2; k++) polygon.Add(starts[o] + k);

                // Its holes, the one reaching furthest right first, each bridged to what is already merged.
                var holes = new List<int>();
                for (int h = 0; h < m_Rings.Count; h++)
                {
                    if (m_Holes[h] && ContainsPoint(m_Rings[o], m_Rings[h][0], m_Rings[h][1])) holes.Add(h);
                }

                float[] pts = points;
                holes.Sort((a, b) => MaxX(pts, starts[b], m_Rings[b].Length / 2).CompareTo(MaxX(pts, starts[a], m_Rings[a].Length / 2)));
                foreach (int h in holes)
                {
                    if (!Bridge(points, polygon, starts[h], m_Rings[h].Length / 2)) return new List<int>();
                }

                if (!EarClip(points, polygon, triangles)) return new List<int>();
            }

            return triangles;
        }

        /// <summary>
        /// The outline shrunk by <paramref name="distance"/> metres (holes grow
        /// by as much), edges kept parallel: the top of a hipped roof
        /// (<c>BuildingMeshBuilder</c>). Ring i of the result is ring i moved
        /// in, point for point. Null when the outline is too narrow for it
        /// anywhere (an edge would turn round or rings would cross).
        /// </summary>
        public FootprintOutline Inset(float distance)
        {
            var rings = new List<float[]>(m_Rings.Count);
            for (int r = 0; r < m_Rings.Count; r++)
            {
                float[] src = m_Rings[r];
                int n = src.Length / 2;
                var dst = new float[src.Length];
                for (int i = 0; i < n; i++)
                {
                    int p = (i + n - 1) % n, q = (i + 1) % n;
                    LeftNormal(src, p, i, out double n0x, out double n0z);
                    LeftNormal(src, i, q, out double n1x, out double n1z);
                    double dot = n0x * n1x + n0z * n1z;
                    if (dot < -0.5) return null; // a spike: the mitre would run far out
                    double k = distance / (1 + dot);
                    dst[2 * i] = (float)(src[2 * i] + (n0x + n1x) * k);
                    dst[2 * i + 1] = (float)(src[2 * i + 1] + (n0z + n1z) * k);
                }

                // Every edge keeps its direction and some length.
                for (int i = 0; i < n; i++)
                {
                    int q = (i + 1) % n;
                    double ex = src[2 * q] - src[2 * i], ez = src[2 * q + 1] - src[2 * i + 1];
                    double fx = dst[2 * q] - dst[2 * i], fz = dst[2 * q + 1] - dst[2 * i + 1];
                    if (ex * fx + ez * fz <= 0 || fx * fx + fz * fz < 0.01) return null;
                }

                if (Math.Sign(SignedArea(dst)) != Math.Sign(SignedArea(src)) || SelfCrosses(dst)) return null;
                rings.Add(dst);
            }

            for (int a = 0; a < rings.Count; a++)
            {
                for (int b = a + 1; b < rings.Count; b++)
                {
                    if (RingsCross(rings[a], rings[b])) return null;
                }
            }

            // A hole that grew past its outer ring has swallowed the roof there.
            for (int h = 0; h < rings.Count; h++)
            {
                if (!m_Holes[h]) continue;
                bool inside = false;
                for (int o = 0; o < rings.Count; o++)
                {
                    if (!m_Holes[o] && ContainsPoint(rings[o], rings[h][0], rings[h][1])) inside = true;
                }

                if (!inside) return null;
            }

            return new FootprintOutline(rings, new List<bool>(m_Holes));
        }

        // ---- Shapes for generated buildings (BuildingGenerator) --------------------------------------------

        /// <summary>
        /// An L: the rectangle (centre, unit forward to the street, half width
        /// across and half depth along it) with a rectangle cut from a back
        /// corner, <paramref name="cutWidth"/> wide and <paramref name="cutDepth"/>
        /// deep, on the right (seen from the street, along Right = (fz, -fx)) or the left.
        /// </summary>
        public static FootprintOutline LShape(float cx, float cz, float fx, float fz, float halfWidth, float halfDepth,
            float cutWidth, float cutDepth, bool right)
        {
            float s = right ? 1f : -1f;
            float w = halfWidth, d = halfDepth;
            var local = new[]
            {
                -s * w, d,
                s * w, d,
                s * w, -d + cutDepth,
                s * (w - cutWidth), -d + cutDepth,
                s * (w - cutWidth), -d,
                -s * w, -d,
            };
            return FromRings(new[] { ToWorld(local, cx, cz, fx, fz) }, 1);
        }

        /// <summary>A block round a courtyard: the rectangle with a rectangle of the given half sizes open in its middle.</summary>
        public static FootprintOutline Courtyard(float cx, float cz, float fx, float fz, float halfWidth, float halfDepth,
            float yardHalfWidth, float yardHalfDepth)
        {
            float[] Box(float w, float d) => new[] { -w, -d, w, -d, w, d, -w, d };
            return FromRings(new[]
            {
                ToWorld(Box(halfWidth, halfDepth), cx, cz, fx, fz),
                ToWorld(Box(yardHalfWidth, yardHalfDepth), cx, cz, fx, fz),
            }, 1);
        }

        /// <summary>Local points (x across along Right = (fz, -fx), z along forward) to map metres.</summary>
        static float[] ToWorld(float[] local, float cx, float cz, float fx, float fz)
        {
            var r = new float[local.Length];
            for (int i = 0; i + 1 < local.Length; i += 2)
            {
                r[i] = cx + fz * local[i] + fx * local[i + 1];
                r[i + 1] = cz - fx * local[i] + fz * local[i + 1];
            }

            return r;
        }

        // ---- Ring geometry --------------------------------------------------------------------------------

        /// <summary>Signed area of a ring of x, z pairs (shoelace): positive counter-clockwise.</summary>
        public static double SignedArea(float[] ring)
        {
            double sum = 0;
            int n = ring.Length / 2;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                sum += (double)ring[2 * j] * ring[2 * i + 1] - (double)ring[2 * i] * ring[2 * j + 1];
            }

            return sum * 0.5;
        }

        /// <summary>Even-odd point in ring test.</summary>
        public static bool ContainsPoint(float[] ring, float x, float z)
        {
            bool inside = false;
            int n = ring.Length / 2;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                float xi = ring[2 * i], zi = ring[2 * i + 1], xj = ring[2 * j], zj = ring[2 * j + 1];
                if ((zi > z) != (zj > z) && x < (xj - xi) * (z - zi) / (zj - zi) + xi) inside = !inside;
            }

            return inside;
        }

        /// <summary>
        /// A ring without its closing repeat, merged near points, straight-line
        /// points and, past <see cref="MaxRingPoints"/>, its least noticeable
        /// points; null when less than a triangle of <see cref="MinRingArea"/> is left.
        /// </summary>
        static float[] Clean(float[] ring)
        {
            if (ring == null || ring.Length < 6) return null;
            var xs = new List<double>();
            var zs = new List<double>();
            for (int i = 0; i + 1 < ring.Length; i += 2)
            {
                double x = ring[i], z = ring[i + 1];
                if (double.IsNaN(x) || double.IsNaN(z) || double.IsInfinity(x) || double.IsInfinity(z)) return null;
                if (xs.Count > 0 && Dist2(xs[xs.Count - 1], zs[zs.Count - 1], x, z) < MinEdge * MinEdge) continue;
                xs.Add(x);
                zs.Add(z);
            }

            while (xs.Count > 1 && Dist2(xs[0], zs[0], xs[xs.Count - 1], zs[zs.Count - 1]) < MinEdge * MinEdge)
            {
                xs.RemoveAt(xs.Count - 1);
                zs.RemoveAt(zs.Count - 1);
            }

            // Straight-line points, then the least noticeable ones (Visvalingam) past the limit.
            bool removed = true;
            while (removed && xs.Count > 3)
            {
                removed = false;
                for (int i = 0; i < xs.Count && xs.Count > 3; i++)
                {
                    int p = (i + xs.Count - 1) % xs.Count, q = (i + 1) % xs.Count;
                    double baseLength = Math.Sqrt(Dist2(xs[p], zs[p], xs[q], zs[q]));
                    double offLine = baseLength < 1e-9 ? 0 : Math.Abs(Cross(xs[p], zs[p], xs[i], zs[i], xs[q], zs[q])) / baseLength;
                    if (offLine < StraightTolerance)
                    {
                        xs.RemoveAt(i);
                        zs.RemoveAt(i);
                        removed = true;
                        i--;
                    }
                }
            }

            while (xs.Count > MaxRingPoints)
            {
                int best = 0;
                double smallest = double.MaxValue;
                for (int i = 0; i < xs.Count; i++)
                {
                    int p = (i + xs.Count - 1) % xs.Count, q = (i + 1) % xs.Count;
                    double a = Math.Abs(Cross(xs[p], zs[p], xs[i], zs[i], xs[q], zs[q]));
                    if (a < smallest) { smallest = a; best = i; }
                }

                xs.RemoveAt(best);
                zs.RemoveAt(best);
            }

            if (xs.Count < 3) return null;
            var r = new float[xs.Count * 2];
            for (int i = 0; i < xs.Count; i++)
            {
                r[2 * i] = (float)xs[i];
                r[2 * i + 1] = (float)zs[i];
            }

            return Math.Abs(SignedArea(r)) < MinRingArea ? null : r;
        }

        static float[] Reverse(float[] ring)
        {
            int n = ring.Length / 2;
            var r = new float[ring.Length];
            for (int i = 0; i < n; i++)
            {
                r[2 * i] = ring[2 * (n - 1 - i)];
                r[2 * i + 1] = ring[2 * (n - 1 - i) + 1];
            }

            return r;
        }

        static double Dist2(double ax, double az, double bx, double bz) => (ax - bx) * (ax - bx) + (az - bz) * (az - bz);

        /// <summary>Twice the signed area of the triangle o, a, b: positive when it turns left.</summary>
        static double Cross(double ox, double oz, double ax, double az, double bx, double bz) => (ax - ox) * (bz - oz) - (az - oz) * (bx - ox);

        /// <summary>The unit normal on the left of edge a to b (inside an outer ring, outside a hole).</summary>
        static void LeftNormal(float[] r, int a, int b, out double nx, out double nz)
        {
            double ex = r[2 * b] - r[2 * a], ez = r[2 * b + 1] - r[2 * a + 1];
            double length = Math.Sqrt(ex * ex + ez * ez);
            if (length < 1e-9) { nx = nz = 0; return; }
            nx = -ez / length;
            nz = ex / length;
        }

        /// <summary>Whether two segments cross or touch, other than at a shared end point.</summary>
        static bool SegmentsCross(double ax, double az, double bx, double bz, double cx, double cz, double dx, double dz)
        {
            double d1 = Cross(cx, cz, dx, dz, ax, az), d2 = Cross(cx, cz, dx, dz, bx, bz);
            double d3 = Cross(ax, az, bx, bz, cx, cz), d4 = Cross(ax, az, bx, bz, dx, dz);
            const double eps = 1e-9;
            return ((d1 > eps && d2 < -eps) || (d1 < -eps && d2 > eps)) && ((d3 > eps && d4 < -eps) || (d3 < -eps && d4 > eps));
        }

        static bool SelfCrosses(float[] r)
        {
            int n = r.Length / 2;
            for (int i = 0; i < n; i++)
            {
                int i1 = (i + 1) % n;
                for (int j = i + 2; j < n; j++)
                {
                    int j1 = (j + 1) % n;
                    if (j1 == i) continue;
                    if (SegmentsCross(r[2 * i], r[2 * i + 1], r[2 * i1], r[2 * i1 + 1], r[2 * j], r[2 * j + 1], r[2 * j1], r[2 * j1 + 1])) return true;
                }
            }

            return false;
        }

        static bool RingsCross(float[] a, float[] b)
        {
            int n = a.Length / 2, m = b.Length / 2;
            for (int i = 0; i < n; i++)
            {
                int i1 = (i + 1) % n;
                for (int j = 0; j < m; j++)
                {
                    int j1 = (j + 1) % m;
                    if (SegmentsCross(a[2 * i], a[2 * i + 1], a[2 * i1], a[2 * i1 + 1], b[2 * j], b[2 * j + 1], b[2 * j1], b[2 * j1 + 1])) return true;
                }
            }

            return false;
        }

        // ---- Triangulation: holes bridged into the outer ring (Eberly), then ear clipping -------------------

        static double MaxX(float[] points, int start, int count)
        {
            double m = double.MinValue;
            for (int k = 0; k < count; k++) m = Math.Max(m, points[2 * (start + k)]);
            return m;
        }

        /// <summary>
        /// Splices a hole into the polygon through a cut from the hole's
        /// rightmost point to a polygon point it can see, so the polygon goes
        /// round the hole and back along the cut.
        /// </summary>
        static bool Bridge(float[] pts, List<int> polygon, int start, int count)
        {
            // The hole's rightmost point.
            int mi = 0;
            for (int k = 1; k < count; k++)
            {
                if (pts[2 * (start + k)] > pts[2 * (start + mi)]) mi = k;
            }

            int m = start + mi;
            double mx = pts[2 * m], mz = pts[2 * m + 1];

            // The nearest polygon edge a ray to +x meets.
            double bestX = double.MaxValue;
            int visible = -1;
            int n = polygon.Count;
            for (int i = 0; i < n; i++)
            {
                int a = polygon[i], b = polygon[(i + 1) % n];
                double ax = pts[2 * a], az = pts[2 * a + 1], bx = pts[2 * b], bz = pts[2 * b + 1];
                if ((az > mz) == (bz > mz)) continue;
                double x = ax + (mz - az) * (bx - ax) / (bz - az);
                if (x < mx - 1e-9 || x >= bestX) continue;
                bestX = x;
                // The end further right sees M, unless a reflex point lies in the way (below).
                visible = ax > bx ? i : (i + 1) % n;
            }

            if (visible < 0) return false;

            // Points of the polygon inside triangle M, hit point, chosen end: take the one at the smallest angle to the ray.
            int vp = polygon[visible];
            double px = pts[2 * vp], pz = pts[2 * vp + 1];
            double bestAngle = double.MaxValue, bestDistance = double.MaxValue;
            int chosen = visible;
            for (int i = 0; i < n; i++)
            {
                int c = polygon[i];
                double cx = pts[2 * c], cz = pts[2 * c + 1];
                if (cx < mx) continue;
                if (!InTriangle(mx, mz, bestX, mz, px, pz, cx, cz) && i != visible) continue;
                // Only points the cut can reach without crossing the polygon.
                if (CutCrosses(pts, polygon, mx, mz, cx, cz)) continue;
                double dx = cx - mx, dz = cz - mz;
                double angle = Math.Abs(Math.Atan2(dz, dx));
                double distance = dx * dx + dz * dz;
                if (angle < bestAngle - 1e-12 || (Math.Abs(angle - bestAngle) <= 1e-12 && distance < bestDistance))
                {
                    bestAngle = angle;
                    bestDistance = distance;
                    chosen = i;
                }
            }

            if (CutCrosses(pts, polygon, mx, mz, pts[2 * polygon[chosen]], pts[2 * polygon[chosen] + 1])) return false;

            var splice = new List<int>(count + 2);
            for (int k = 0; k <= count; k++) splice.Add(start + (mi + k) % count);
            splice.Add(polygon[chosen]);
            polygon.InsertRange(chosen + 1, splice);
            return true;
        }

        static bool CutCrosses(float[] pts, List<int> polygon, double ax, double az, double bx, double bz)
        {
            int n = polygon.Count;
            for (int i = 0; i < n; i++)
            {
                int c = polygon[i], d = polygon[(i + 1) % n];
                if (SegmentsCross(ax, az, bx, bz, pts[2 * c], pts[2 * c + 1], pts[2 * d], pts[2 * d + 1])) return true;
            }

            return false;
        }

        static bool InTriangle(double ax, double az, double bx, double bz, double cx, double cz, double px, double pz)
        {
            double d1 = Cross(ax, az, bx, bz, px, pz), d2 = Cross(bx, bz, cx, cz, px, pz), d3 = Cross(cx, cz, ax, az, px, pz);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        /// <summary>Cuts a counter-clockwise polygon (point indices) into triangles; false when it gets stuck.</summary>
        static bool EarClip(float[] pts, List<int> polygon, List<int> triangles)
        {
            var v = new List<int>(polygon);
            int guard = v.Count * v.Count + 16;
            int i = 0;
            while (v.Count > 3 && guard-- > 0)
            {
                int n = v.Count;
                int p = v[(i + n - 1) % n], c = v[i % n], q = v[(i + 1) % n];
                double cross = Cross(pts[2 * p], pts[2 * p + 1], pts[2 * c], pts[2 * c + 1], pts[2 * q], pts[2 * q + 1]);
                if (Math.Abs(cross) < 1e-9 && !SamePoint(pts, p, q))
                {
                    // A straight-line point (the end of a cut can leave one): drop it, no triangle.
                    v.RemoveAt(i % n);
                    continue;
                }

                if (cross > 0 && IsEar(pts, v, p, c, q))
                {
                    triangles.Add(p);
                    triangles.Add(c);
                    triangles.Add(q);
                    v.RemoveAt(i % n);
                    i = Math.Max(0, (i % n) - 1);
                    continue;
                }

                i = (i + 1) % n;
            }

            if (v.Count == 3)
            {
                double cross = Cross(pts[2 * v[0]], pts[2 * v[0] + 1], pts[2 * v[1]], pts[2 * v[1] + 1], pts[2 * v[2]], pts[2 * v[2] + 1]);
                if (cross > 1e-9)
                {
                    triangles.Add(v[0]);
                    triangles.Add(v[1]);
                    triangles.Add(v[2]);
                }

                return true;
            }

            return v.Count < 3;
        }

        static bool SamePoint(float[] pts, int a, int b) => pts[2 * a] == pts[2 * b] && pts[2 * a + 1] == pts[2 * b + 1];

        static bool IsEar(float[] pts, List<int> v, int p, int c, int q)
        {
            double ax = pts[2 * p], az = pts[2 * p + 1], bx = pts[2 * c], bz = pts[2 * c + 1], cx = pts[2 * q], cz = pts[2 * q + 1];
            foreach (int k in v)
            {
                if (k == p || k == c || k == q) continue;
                if (SamePoint(pts, k, p) || SamePoint(pts, k, c) || SamePoint(pts, k, q)) continue;
                double kx = pts[2 * k], kz = pts[2 * k + 1];
                if (InTriangle(ax, az, bx, bz, cx, cz, kx, kz)) return false;
            }

            return true;
        }
    }
}
