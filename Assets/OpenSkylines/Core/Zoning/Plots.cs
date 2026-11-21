using System;
using System.Collections.Generic;
using OpenSkylines.Core.Roads;
using Unity.Mathematics;

namespace OpenSkylines.Core.Zoning
{
    /// <summary>An oriented rectangle on the ground (X/Z), for plots, footprints and overlap tests.</summary>
    public struct Rect2
    {
        public float2 Centre;

        /// <summary>Unit direction of the rectangle's depth axis. For a plot it points from the plot to its street.</summary>
        public float2 Forward;

        /// <summary>Half the width (across Forward) and half the depth (along Forward).</summary>
        public float2 HalfSize;

        public Rect2(float2 centre, float2 forward, float2 halfSize)
        {
            Centre = centre;
            Forward = math.normalizesafe(forward, new float2(0f, 1f));
            HalfSize = halfSize;
        }

        /// <summary>Unit direction across the rectangle, to the right of Forward.</summary>
        public readonly float2 Right => new float2(Forward.y, -Forward.x);

        public readonly float Area => HalfSize.x * HalfSize.y * 4f;

        /// <summary>A point given in the rectangle's own axes (x across, y along Forward).</summary>
        public readonly float2 Point(float2 local) => Centre + Right * local.x + Forward * local.y;

        public readonly void Corners(Span<float2> corners)
        {
            corners[0] = Point(new float2(-HalfSize.x, -HalfSize.y));
            corners[1] = Point(new float2(HalfSize.x, -HalfSize.y));
            corners[2] = Point(new float2(HalfSize.x, HalfSize.y));
            corners[3] = Point(new float2(-HalfSize.x, HalfSize.y));
        }

        public readonly bool Contains(float2 p, float margin = 0f)
        {
            float2 d = p - Centre;
            return math.abs(math.dot(d, Right)) <= HalfSize.x + margin && math.abs(math.dot(d, Forward)) <= HalfSize.y + margin;
        }

        /// <summary>Bounds on X/Z as (min.x, min.z, max.x, max.z).</summary>
        public readonly float4 Bounds()
        {
            float2 extent = math.abs(Right) * HalfSize.x + math.abs(Forward) * HalfSize.y;
            return new float4(Centre - extent, Centre + extent);
        }

        /// <summary>Whether two rectangles overlap by more than a sliver (separating axis test).</summary>
        public static bool Overlap(in Rect2 a, in Rect2 b, float tolerance = 0.05f)
        {
            return !Separated(a, b, a.Right, tolerance) && !Separated(a, b, a.Forward, tolerance) &&
                   !Separated(a, b, b.Right, tolerance) && !Separated(a, b, b.Forward, tolerance);
        }

        static bool Separated(in Rect2 a, in Rect2 b, float2 axis, float tolerance)
        {
            float ra = math.abs(math.dot(a.Right, axis)) * a.HalfSize.x + math.abs(math.dot(a.Forward, axis)) * a.HalfSize.y;
            float rb = math.abs(math.dot(b.Right, axis)) * b.HalfSize.x + math.abs(math.dot(b.Forward, axis)) * b.HalfSize.y;
            return math.abs(math.dot(b.Centre - a.Centre, axis)) >= ra + rb - tolerance;
        }
    }

    /// <summary>
    /// A rectangle of land facing a road, on which one building may stand.
    /// Plots are derived from the roads and the zoning, rebuilt when either
    /// changes; plots under existing buildings are kept.
    /// </summary>
    public struct Plot
    {
        public Rect2 Area;

        /// <summary>The zone (zoning-layer value: index + 1) the whole plot lies in.</summary>
        public byte Zone;

        /// <summary>Key of the road stretch it faces.</summary>
        public ulong RoadKey;

        /// <summary>Stable key of the plot: its road, side and place along the road.</summary>
        public ulong Key;

        public readonly float Frontage => Area.HalfSize.x * 2f;
        public readonly float Depth => Area.HalfSize.y * 2f;

        /// <summary>Middle of the street side.</summary>
        public readonly float2 FrontMiddle => Area.Centre + Area.Forward * Area.HalfSize.y;
    }

    /// <summary>
    /// Cuts the land along roads into rectangular plots: first implementation
    /// of the plot design (see docs/design/LAND.md). Walks every road stretch
    /// in key order, on each side, laying plots one after the other with
    /// frontages and depths from the zone's rules, shrinking a plot that would
    /// overlap a road or another plot. Deterministic for a given seed.
    /// </summary>
    public sealed class PlotLayout
    {
        /// <summary>Gap kept free beside a junction before the first plot.</summary>
        public const float CornerMargin = 2f;

        /// <summary>Step along the road when nothing can be placed.</summary>
        public const float Step = 2f;

        /// <summary>Road pieces used for overlap tests are about this long.</summary>
        const float PieceLength = 8f;

        const float GridCell = 32f;

        readonly List<Plot> m_Plots = new List<Plot>();
        readonly List<Rect2> m_Roads = new List<Rect2>();
        readonly Dictionary<long, List<int>> m_RoadGrid = new Dictionary<long, List<int>>();
        readonly Dictionary<long, List<int>> m_PlotGrid = new Dictionary<long, List<int>>();
        readonly List<RoadEdge> m_Edges = new List<RoadEdge>();

        public IReadOnlyList<Plot> Plots => m_Plots;

        /// <summary>
        /// Lays out plots.
        /// </summary>
        /// <param name="roads">The road network.</param>
        /// <param name="zoneAt">Zoning-layer value at a point (0: not zoned).</param>
        /// <param name="zoneOf">Rules of a zoning-layer value, or null.</param>
        /// <param name="occupied">Plots that must stay as they are (they hold buildings).</param>
        /// <param name="bounds">The map, as (min.x, min.z, max.x, max.z).</param>
        /// <param name="seed">World seed.</param>
        public void Build(IRoadFrontageSource roads, Func<float2, byte> zoneAt, Func<byte, ZoneRules> zoneOf,
            IReadOnlyList<Plot> occupied, float4 bounds, uint seed)
        {
            m_Plots.Clear();
            m_Roads.Clear();
            m_RoadGrid.Clear();
            m_PlotGrid.Clear();
            m_Edges.Clear();

            roads.CollectEdges(m_Edges);
            m_Edges.Sort((a, b) => a.Key.CompareTo(b.Key));
            foreach (RoadEdge edge in m_Edges)
            {
                AddRoadPieces(edge);
            }

            if (occupied != null)
            {
                foreach (Plot p in occupied)
                {
                    AddPlot(p);
                }
            }

            foreach (RoadEdge edge in m_Edges)
            {
                LayAlong(edge, 1, zoneAt, zoneOf, bounds, seed);
                LayAlong(edge, -1, zoneAt, zoneOf, bounds, seed);
            }
        }

        /// <summary>The plot containing a point, or -1.</summary>
        public int PlotAt(float2 p)
        {
            if (!m_PlotGrid.TryGetValue(CellKey(GridCellOf(p)), out List<int> list)) return -1;
            foreach (int i in list)
            {
                if (m_Plots[i].Area.Contains(p)) return i;
            }

            return -1;
        }

        void AddRoadPieces(in RoadEdge edge)
        {
            float length = edge.Curve.Length();
            int pieces = math.max(1, (int)math.ceil(length / PieceLength));
            for (int k = 0; k < pieces; k++)
            {
                float3 a = edge.Curve.Position(k / (float)pieces);
                float3 b = edge.Curve.Position((k + 1) / (float)pieces);
                float2 dir = b.xz - a.xz;
                float len = math.length(dir);
                if (len < 1e-3f) continue;
                // A little shorter than the road is wide, so a plot may touch the pavement's edge.
                var piece = new Rect2((a.xz + b.xz) * 0.5f, dir / len, new float2(edge.HalfWidth - 0.25f, len * 0.5f + edge.HalfWidth * 0.5f));
                m_Roads.Add(piece);
                Insert(m_RoadGrid, piece.Bounds(), m_Roads.Count - 1);
            }
        }

        void AddPlot(in Plot plot)
        {
            m_Plots.Add(plot);
            Insert(m_PlotGrid, plot.Area.Bounds(), m_Plots.Count - 1);
        }

        void LayAlong(in RoadEdge edge, int side, Func<float2, byte> zoneAt, Func<byte, ZoneRules> zoneOf, float4 bounds, uint seed)
        {
            // Arc-length table for the frontage part of the curve.
            Bezier3 front = edge.Curve.Sub(edge.FrontageStartT, edge.FrontageEndT);
            const int samples = 64;
            Span<float> lengths = stackalloc float[samples + 1];
            lengths[0] = 0f;
            float3 previous = front.Position(0f);
            for (int k = 1; k <= samples; k++)
            {
                float3 p = front.Position(k / (float)samples);
                lengths[k] = lengths[k - 1] + math.distance(p.xz, previous.xz);
                previous = p;
            }

            float total = lengths[samples];
            float s = CornerMargin;
            float end = total - CornerMargin;
            int index = 0;
            while (s < end)
            {
                float2 probe = FrontPoint(front, lengths, s + 0.5f, edge.HalfWidth + 1f, side, out _);
                byte zone = zoneAt(probe);
                ZoneRules rules = zone == 0 ? null : zoneOf(zone);
                if (rules == null || !rules.AllowsBuildings)
                {
                    s += Step;
                    continue;
                }

                var random = new Unity.Mathematics.Random(math.max(1u, math.hash(new uint4((uint)edge.Key, (uint)(edge.Key >> 32), (uint)(side + 2) * 7919u + (uint)index, seed))));
                index++;
                float frontage = math.round(random.NextFloat(rules.MinFrontage, rules.MaxFrontage) * 2f) * 0.5f;
                float depth = math.round(random.NextFloat(rules.MinDepth, rules.MaxDepth));
                if (s + frontage > end) frontage = end - s;
                if (frontage < rules.MinFrontage)
                {
                    break;
                }

                if (TryPlace(front, lengths, edge, side, s, frontage, depth, rules, zone, zoneAt, bounds, out Plot plot) ||
                    (frontage > rules.MinFrontage && TryPlace(front, lengths, edge, side, s, rules.MinFrontage, depth, rules, zone, zoneAt, bounds, out plot)))
                {
                    plot.Key = ((ulong)math.hash(new uint3((uint)edge.Key, (uint)(edge.Key >> 32), (uint)(side + 2))) << 32) | (uint)math.round(s * 2f);
                    AddPlot(plot);
                    s += plot.Frontage;
                }
                else
                {
                    s += Step;
                }
            }
        }

        bool TryPlace(in Bezier3 front, ReadOnlySpan<float> lengths, in RoadEdge edge, int side, float s, float frontage, float depth,
            ZoneRules rules, byte zone, Func<float2, byte> zoneAt, float4 bounds, out Plot plot)
        {
            plot = default;
            float2 frontMiddle = FrontPoint(front, lengths, s + frontage * 0.5f, edge.HalfWidth, side, out float2 inward);
            for (float d = depth; d >= rules.MinDepth - 0.01f; d = d > rules.MinDepth ? math.max(rules.MinDepth, math.round(d * 0.85f)) : -1f)
            {
                var area = new Rect2(frontMiddle + inward * (d * 0.5f), -inward, new float2(frontage * 0.5f, d * 0.5f));
                if (Fits(area, zone, zoneAt, bounds))
                {
                    plot = new Plot { Area = area, Zone = zone, RoadKey = edge.Key };
                    return true;
                }
            }

            return false;
        }

        bool Fits(in Rect2 area, byte zone, Func<float2, byte> zoneAt, float4 bounds)
        {
            Span<float2> corners = stackalloc float2[4];
            area.Corners(corners);
            foreach (float2 c in corners)
            {
                if (c.x < bounds.x || c.y < bounds.y || c.x > bounds.z || c.y > bounds.w) return false;
            }

            // The whole plot must lie in the one zone: corners (a metre in) and the middle.
            float2 inset = math.max(area.HalfSize - 1f, area.HalfSize * 0.5f);
            for (int k = 0; k < 4; k++)
            {
                float2 sign = new float2(k == 1 || k == 2 ? 1f : -1f, k >= 2 ? 1f : -1f);
                if (zoneAt(area.Point(sign * inset)) != zone) return false;
            }

            if (zoneAt(area.Centre) != zone) return false;

            float4 b = area.Bounds();
            if (HitsAny(m_RoadGrid, m_Roads, area, b)) return false;
            if (HitsAny(m_PlotGrid, null, area, b)) return false;
            return true;
        }

        bool HitsAny(Dictionary<long, List<int>> grid, List<Rect2> rects, in Rect2 area, float4 b)
        {
            int2 lo = GridCellOf(b.xy), hi = GridCellOf(b.zw);
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    if (!grid.TryGetValue(CellKey(new int2(i, j)), out List<int> list)) continue;
                    foreach (int k in list)
                    {
                        Rect2 other = rects != null ? rects[k] : m_Plots[k].Area;
                        if (Rect2.Overlap(area, other)) return true;
                    }
                }
            }

            return false;
        }

        /// <summary>Point at arc length s along the frontage, offset sideways; inward points away from the road.</summary>
        static float2 FrontPoint(in Bezier3 front, ReadOnlySpan<float> lengths, float s, float offset, int side, out float2 inward)
        {
            int samples = lengths.Length - 1;
            float t = 1f;
            for (int k = 1; k <= samples; k++)
            {
                if (lengths[k] >= s)
                {
                    float span = lengths[k] - lengths[k - 1];
                    float f = span > 1e-5f ? (s - lengths[k - 1]) / span : 0f;
                    t = (k - 1 + f) / samples;
                    break;
                }
            }

            float3 right = front.Right(t);
            inward = math.normalizesafe(right.xz * side);
            return front.Position(t).xz + inward * offset;
        }

        static int2 GridCellOf(float2 p) => (int2)math.floor(p / GridCell);

        static long CellKey(int2 c) => ((long)c.x << 32) ^ (uint)c.y;

        static void Insert(Dictionary<long, List<int>> grid, float4 b, int index)
        {
            int2 lo = GridCellOf(b.xy), hi = GridCellOf(b.zw);
            for (int j = lo.y; j <= hi.y; j++)
            {
                for (int i = lo.x; i <= hi.x; i++)
                {
                    long key = CellKey(new int2(i, j));
                    if (!grid.TryGetValue(key, out List<int> list))
                    {
                        grid[key] = list = new List<int>();
                    }

                    list.Add(index);
                }
            }
        }
    }
}
