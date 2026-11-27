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
    /// Which sides of a plot are open, left and right as seen from the street
    /// (left is the plot's <see cref="Rect2.Right"/> side): no plot of the
    /// same zone beside it there, so a row of attached buildings ends; a
    /// corner when a street runs along that side.
    /// </summary>
    [Flags]
    public enum PlotEnds : byte
    {
        None = 0,
        OpenLeft = 1,
        OpenRight = 2,
        CornerLeft = 4,
        CornerRight = 8,
    }

    /// <summary>
    /// The widths of the models that can grow in a zone, by where they go in a
    /// row (<see cref="Assets.AssetDefinition.Placement"/>), so plots can be cut
    /// to fit them: a terrace house's plot is its own width, a detached house's
    /// its width and the side gaps. Sorted, metres.
    /// </summary>
    public sealed class PlotWidths
    {
        public float[] Any = Array.Empty<float>();
        public float[] EndLeft = Array.Empty<float>(), EndRight = Array.Empty<float>();
        public float[] CornerLeft = Array.Empty<float>(), CornerRight = Array.Empty<float>();

        public bool IsEmpty => Any.Length == 0 && EndLeft.Length == 0 && EndRight.Length == 0 && CornerLeft.Length == 0 && CornerRight.Length == 0;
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

        /// <summary>Its open sides and corners (derived when the plots are laid out).</summary>
        public PlotEnds Ends;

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
        readonly List<ulong> m_RoadKeys = new List<ulong>();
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
        /// <param name="widthsFor">The widths of the models that can grow in a zone, to cut plots to fit them; null for random frontages within the zone's rules.</param>
        /// <param name="real">Real parcels of an imported map (OSM or cadastre, see <see cref="PlaceReal"/>), in key order; laid before generated plots.</param>
        public void Build(IRoadFrontageSource roads, Func<float2, byte> zoneAt, Func<byte, ZoneRules> zoneOf,
            IReadOnlyList<Plot> occupied, float4 bounds, uint seed, Func<ZoneRules, PlotWidths> widthsFor = null,
            IReadOnlyList<(ulong key, Rect2 area)> real = null)
        {
            m_WidthsFor = widthsFor;
            m_Plots.Clear();
            m_Roads.Clear();
            m_RoadKeys.Clear();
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

            if (real != null)
            {
                foreach ((ulong key, Rect2 area) in real)
                {
                    PlaceReal(key, area, zoneAt, zoneOf, bounds);
                }
            }

            foreach (RoadEdge edge in m_Edges)
            {
                LayAlong(edge, 1, zoneAt, zoneOf, bounds, seed);
                LayAlong(edge, -1, zoneAt, zoneOf, bounds, seed);
            }

            for (int i = 0; i < m_Plots.Count; i++)
            {
                Plot p = m_Plots[i];
                p.Ends = EndsOf(i);
                m_Plots[i] = p;
            }
        }

        Func<ZoneRules, PlotWidths> m_WidthsFor;

        /// <summary>How far beside a plot a street makes it a corner plot, metres.</summary>
        const float CornerReach = 10f;

        /// <summary>
        /// Which sides of a plot are open: probed just outside each side edge,
        /// near the street, for a plot of the same zone; an open side with a
        /// road within <see cref="CornerReach"/> is a corner.
        /// </summary>
        PlotEnds EndsOf(int index)
        {
            Rect2 a = m_Plots[index].Area;
            float y = a.HalfSize.y - math.min(3f, a.HalfSize.y * 0.5f);
            PlotEnds ends = PlotEnds.None;
            for (int side = 1; side >= -1; side -= 2)
            {
                // +1 is the plot's Right axis: the left as seen from the street.
                int other = PlotAt(a.Point(new float2(side * (a.HalfSize.x + 0.75f), y)));
                if (other >= 0 && other != index && m_Plots[other].Zone == m_Plots[index].Zone) continue;
                ends |= side > 0 ? PlotEnds.OpenLeft : PlotEnds.OpenRight;
                for (float d = 2f; d <= CornerReach; d += 2f)
                {
                    if (RoadAt(a.Point(new float2(side * (a.HalfSize.x + d), y))))
                    {
                        ends |= side > 0 ? PlotEnds.CornerLeft : PlotEnds.CornerRight;
                        break;
                    }
                }
            }

            return ends;
        }

        bool RoadAt(float2 p) => RoadPieceAt(p) >= 0;

        /// <summary>The road piece containing a point, or -1.</summary>
        int RoadPieceAt(float2 p)
        {
            if (!m_RoadGrid.TryGetValue(CellKey(GridCellOf(p)), out List<int> list)) return -1;
            foreach (int k in list)
            {
                if (m_Roads[k].Contains(p)) return k;
            }

            return -1;
        }

        /// <summary>How far from a real parcel a road may be for the parcel to face it, metres.</summary>
        public const float RealStreetReach = 12f;

        /// <summary>A real parcel wider than this many times the zone's widest frontage is left to generated plots.</summary>
        public const float RealMaxFrontageFactor = 3f;

        /// <summary>How much of a real parcel's street side may be given up where the road model is wider than the street was, metres.</summary>
        public const float RealMaxFrontTrim = 6f;

        /// <summary>
        /// Lays a plot on a real parcel (issue #261; docs/design/LAND.md
        /// "Plots"): where the zone at its middle allows buildings, facing the
        /// nearest road within <see cref="RealStreetReach"/> of one of its
        /// sides, no narrower than half the zone's narrowest frontage nor wider
        /// than <see cref="RealMaxFrontageFactor"/> times its widest, and no
        /// shallower than half its shallowest. A parcel deeper than the zone's
        /// deepest plot keeps its front part; one that overlaps the road gives
        /// up to <see cref="RealMaxFrontTrim"/> of its front. It must lie in
        /// the one zone and overlap no road and no other plot (a building
        /// standing on it already holds it); otherwise generated plots cover
        /// the land as before.
        /// </summary>
        void PlaceReal(ulong key, in Rect2 parcel, Func<float2, byte> zoneAt, Func<byte, ZoneRules> zoneOf, float4 bounds)
        {
            byte zone = zoneAt(parcel.Centre);
            ZoneRules rules = zone == 0 ? null : zoneOf(zone);
            if (rules == null || !rules.AllowsBuildings) return;
            if (!FacingStreet(parcel, out Rect2 area, out ulong roadKey)) return;
            float frontage = area.HalfSize.x * 2f;
            if (frontage < rules.MinFrontage * 0.5f || frontage > rules.MaxFrontage * RealMaxFrontageFactor) return;
            float depth = math.min(area.HalfSize.y * 2f, rules.MaxDepth);
            float2 front = area.Centre + area.Forward * area.HalfSize.y;
            float minDepth = math.max(3f, rules.MinDepth * 0.5f);
            for (float trim = 0f; trim <= RealMaxFrontTrim; trim += 1f)
            {
                float d = depth - trim;
                if (d < minDepth) return;
                // The back stays where it is; the street side moves back by the trim.
                float2 back = front - area.Forward * depth;
                var a = new Rect2(back + area.Forward * (d * 0.5f), area.Forward, new float2(area.HalfSize.x, d * 0.5f));
                if (Fits(a, zone, zoneAt, bounds))
                {
                    AddPlot(new Plot { Area = a, Zone = zone, RoadKey = roadKey, Key = key });
                    return;
                }
            }
        }

        /// <summary>
        /// Turns a parcel's rectangle to face the road nearest to one of its
        /// four sides (probed at the side's middle and quarter points, a metre
        /// at a time out to <see cref="RealStreetReach"/>); the nearest wins,
        /// then the first side in the order forward, back, right, left.
        /// </summary>
        bool FacingStreet(in Rect2 parcel, out Rect2 area, out ulong roadKey)
        {
            area = parcel;
            roadKey = 0;
            float best = float.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                float2 dir = k == 0 ? parcel.Forward : k == 1 ? -parcel.Forward : k == 2 ? parcel.Right : -parcel.Right;
                float2 half = k < 2 ? parcel.HalfSize : parcel.HalfSize.yx;
                float2 across = new float2(dir.y, -dir.x);
                bool found = false;
                for (float d = 0.5f; d <= RealStreetReach && d < best && !found; d += 1f)
                {
                    for (int s = -1; s <= 1 && !found; s++)
                    {
                        int piece = RoadPieceAt(parcel.Centre + dir * (half.y + d) + across * (s * half.x * 0.5f));
                        if (piece < 0) continue;
                        best = d;
                        area = new Rect2(parcel.Centre, dir, half);
                        roadKey = m_RoadKeys[piece];
                        found = true;
                    }
                }
            }

            return best < float.MaxValue;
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
                m_RoadKeys.Add(edge.Key);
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
            float lastEnd = -1f;
            byte lastZone = 0;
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
                float minFrontage = rules.MinFrontage;
                PlotWidths widths = m_WidthsFor?.Invoke(rules);
                if (widths != null && !widths.IsEmpty)
                {
                    bool runStart = lastZone != zone || math.abs(s - lastEnd) > 0.01f;
                    if (FrontageFor(widths, rules, ref random, side, runStart, s <= CornerMargin + 0.01f && edge.FrontageStartT > 1e-3f,
                            end - s, edge.FrontageEndT < 1f - 1e-3f, out float fitted))
                    {
                        frontage = fitted;
                        // A terrace house's plot is its own width, under the zone's usual minimum if need be.
                        minFrontage = math.min(minFrontage, frontage);
                    }
                }

                if (s + frontage > end) frontage = end - s;
                if (frontage < minFrontage)
                {
                    break;
                }

                if (TryPlace(front, lengths, edge, side, s, frontage, depth, rules, zone, zoneAt, bounds, out Plot plot) ||
                    (frontage > minFrontage && TryPlace(front, lengths, edge, side, s, minFrontage, depth, rules, zone, zoneAt, bounds, out plot)))
                {
                    plot.Key = ((ulong)math.hash(new uint3((uint)edge.Key, (uint)(edge.Key >> 32), (uint)(side + 2))) << 32) | (uint)math.round(s * 2f);
                    AddPlot(plot);
                    s += plot.Frontage;
                    lastEnd = s;
                    lastZone = zone;
                }
                else
                {
                    s += Step;
                }
            }
        }

        /// <summary>
        /// A frontage cut to fit a model that can grow in the zone: its width,
        /// plus the side gaps and up to a metre and a half more for a detached
        /// one. The first plot of a row takes an end or corner model's width and
        /// so does the last that fits before the row's end, so the row can close
        /// with a gable or turn the corner. False when no model fits what is
        /// left: the plot then takes a random frontage within the zone's rules.
        /// </summary>
        static bool FrontageFor(PlotWidths widths, ZoneRules rules, ref Unity.Mathematics.Random random, int side, bool runStart, bool startCorner,
            float remaining, bool endCorner, out float frontage)
        {
            frontage = 0f;
            bool attached = rules.SideSetback < 0.5f;
            float gaps = 2f * rules.SideSetback;
            // Seen from the street, a row on the right of the road (+1) runs from right to left.
            bool startIsLeft = side < 0;
            float smallest = widths.Any.Length > 0 ? widths.Any[0] : 0f;

            float[] pool = widths.Any;
            if (runStart)
            {
                float[] start = startCorner ? (startIsLeft ? widths.CornerLeft : widths.CornerRight) : (startIsLeft ? widths.EndLeft : widths.EndRight);
                if (start.Length == 0 && startCorner) start = startIsLeft ? widths.EndLeft : widths.EndRight;
                if (start.Length > 0) pool = start;
            }
            else
            {
                // The last plot before the row ends: an end or corner model, when nothing else fits after it.
                float[] last = endCorner ? (startIsLeft ? widths.CornerRight : widths.CornerLeft) : (startIsLeft ? widths.EndRight : widths.EndLeft);
                if (last.Length == 0 && endCorner) last = startIsLeft ? widths.EndRight : widths.EndLeft;
                foreach (float w in last)
                {
                    float f = w + gaps;
                    if (f <= remaining && remaining - f < smallest + gaps)
                    {
                        frontage = f;
                        return true;
                    }
                }
            }

            Span<float> fits = stackalloc float[math.min(64, pool.Length)];
            int n = 0;
            foreach (float w in pool)
            {
                if (n == fits.Length) break;
                float f = w + gaps;
                if (f > remaining || f > rules.MaxFrontage + 0.01f || (!attached && f < rules.MinFrontage - 0.01f)) continue;
                fits[n++] = f;
            }

            if (n == 0) return false;
            frontage = fits[random.NextInt(n)];
            if (!attached)
            {
                frontage = math.min(math.min(rules.MaxFrontage, remaining), frontage + math.round(random.NextFloat(0f, 1.5f) * 2f) * 0.5f);
            }

            return true;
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
